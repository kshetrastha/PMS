using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pms.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Stay View. <c>room_occupancies</c> holds one row per room line that has a room (while the booking is live) and one per out-of-order
    /// period, and an exclusion constraint refuses two rows of one room whose nights overlap. The end date is exclusive, so a departure and
    /// an arrival share a day. The table is derived data: only the triggers below write it, so no code path can skip the check, and it is
    /// not in the EF model. The constraint is checked at commit, so one transaction may swap rooms or change dates and room together.
    /// </summary>
    public partial class StayView : Migration
    {
        private const string Occupancies = """
            CREATE EXTENSION IF NOT EXISTS btree_gist;

            CREATE TABLE room_occupancies (
              source_id   uuid PRIMARY KEY,
              kind        varchar(8) NOT NULL CHECK (kind IN ('stay', 'block')),
              property_id uuid NOT NULL REFERENCES properties (id) ON DELETE CASCADE,
              room_id     uuid NOT NULL REFERENCES rooms (id) ON DELETE CASCADE,
              from_date   date NOT NULL,
              to_date     date NOT NULL,
              CONSTRAINT ck_room_occupancies_dates CHECK (to_date > from_date),
              CONSTRAINT ex_room_occupancies_overlap EXCLUDE USING gist (room_id WITH =, daterange(from_date, to_date) WITH &&)
                DEFERRABLE INITIALLY DEFERRED
            );
            COMMENT ON TABLE room_occupancies IS 'Derived by triggers from reservation_rooms, reservations and room_status_periods. Do not write to it.';

            -- What the bookings and blocks say should be in the table.
            CREATE VIEW room_occupancy_sources AS
              SELECT l.id AS source_id, 'stay'::varchar(8) AS kind, l.property_id, l.assigned_room_id AS room_id,
                     COALESCE(l.assigned_room_from, r.arrival) AS from_date,
                     GREATEST(r.departure, COALESCE(l.assigned_room_from, r.arrival) + 1) AS to_date
              FROM reservation_rooms l JOIN reservations r ON r.id = l.reservation_id
              WHERE l.assigned_room_id IS NOT NULL AND NOT l.is_cancelled AND r.status IN ('Tentative', 'OnHold', 'Confirmed', 'CheckedIn')
              UNION ALL
              SELECT p.id, 'block', p.property_id, p.room_id, p.start_date, p.end_date + 1
              FROM room_status_periods p
              WHERE p.status = 'OutOfOrder' AND NOT p.is_cancelled AND p.end_date >= p.start_date;

            CREATE FUNCTION pms_sync_room_occupancy(ids uuid[]) RETURNS void LANGUAGE sql SECURITY DEFINER SET search_path FROM CURRENT AS $$
              DELETE FROM room_occupancies o WHERE o.source_id = ANY(ids)
                AND NOT EXISTS (SELECT 1 FROM room_occupancy_sources s WHERE s.source_id = o.source_id);
              INSERT INTO room_occupancies AS o (source_id, kind, property_id, room_id, from_date, to_date)
              SELECT s.source_id, s.kind, s.property_id, s.room_id, s.from_date, s.to_date FROM room_occupancy_sources s WHERE s.source_id = ANY(ids)
              ON CONFLICT (source_id) DO UPDATE SET room_id = EXCLUDED.room_id, from_date = EXCLUDED.from_date, to_date = EXCLUDED.to_date
              WHERE (o.room_id, o.from_date, o.to_date) IS DISTINCT FROM (EXCLUDED.room_id, EXCLUDED.from_date, EXCLUDED.to_date);
            $$;

            CREATE FUNCTION pms_room_occupancy_row() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path FROM CURRENT AS $$
            BEGIN
              PERFORM pms_sync_room_occupancy(ARRAY[COALESCE(NEW.id, OLD.id)]);
              RETURN NULL;
            END $$;

            CREATE FUNCTION pms_room_occupancy_reservation() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path FROM CURRENT AS $$
            BEGIN
              PERFORM pms_sync_room_occupancy(ARRAY(SELECT id FROM reservation_rooms WHERE reservation_id = NEW.id));
              RETURN NULL;
            END $$;
            """;

        // Existing double-bookings must be put right by hand: guessing which guest loses the room is not a migration's job.
        private const string Backfill = """
            UPDATE reservation_rooms l SET assigned_room_from = m.from_date
            FROM (SELECT DISTINCT ON (line_id) line_id, from_date, to_room_id FROM stay_changes WHERE kind = 'Move' ORDER BY line_id, at_utc DESC) m
            WHERE m.line_id = l.id AND m.to_room_id = l.assigned_room_id;

            DO $$
            DECLARE clashes text;
            BEGIN
              SELECT string_agg(format('room %s: %s and %s', x.room_number, x.a, x.b), '; ') INTO clashes FROM (
                SELECT rm.room_number,
                       COALESCE((SELECT r.confirmation_number FROM reservation_rooms l JOIN reservations r ON r.id = l.reservation_id WHERE l.id = a.source_id), 'block')
                         || format(' (%s to %s)', a.from_date, a.to_date) AS a,
                       COALESCE((SELECT r.confirmation_number FROM reservation_rooms l JOIN reservations r ON r.id = l.reservation_id WHERE l.id = b.source_id), 'block')
                         || format(' (%s to %s)', b.from_date, b.to_date) AS b
                FROM room_occupancy_sources a
                JOIN room_occupancy_sources b ON b.room_id = a.room_id AND b.source_id > a.source_id AND b.from_date < a.to_date AND b.to_date > a.from_date
                JOIN rooms rm ON rm.id = a.room_id
                ORDER BY rm.room_number LIMIT 50) x;
              IF clashes IS NOT NULL THEN
                RAISE EXCEPTION 'Rooms are double-booked; unassign or move one booking of each pair, then migrate again: %', clashes;
              END IF;
            END $$;

            INSERT INTO room_occupancies (source_id, kind, property_id, room_id, from_date, to_date)
            SELECT source_id, kind, property_id, room_id, from_date, to_date FROM room_occupancy_sources;
            SET CONSTRAINTS ex_room_occupancies_overlap IMMEDIATE;

            CREATE TRIGGER trg_reservation_rooms_occupancy_ins AFTER INSERT OR DELETE ON reservation_rooms
              FOR EACH ROW EXECUTE FUNCTION pms_room_occupancy_row();
            CREATE TRIGGER trg_reservation_rooms_occupancy_upd AFTER UPDATE OF assigned_room_id, assigned_room_from, is_cancelled ON reservation_rooms
              FOR EACH ROW EXECUTE FUNCTION pms_room_occupancy_row();
            CREATE TRIGGER trg_reservations_occupancy AFTER UPDATE OF arrival, departure, status ON reservations
              FOR EACH ROW EXECUTE FUNCTION pms_room_occupancy_reservation();
            CREATE TRIGGER trg_room_status_periods_occupancy AFTER INSERT OR UPDATE OR DELETE ON room_status_periods
              FOR EACH ROW EXECUTE FUNCTION pms_room_occupancy_row();

            REVOKE EXECUTE ON FUNCTION pms_sync_room_occupancy(uuid[]) FROM PUBLIC;
            DO $$ BEGIN
              IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'pms_app') THEN
                REVOKE INSERT, UPDATE, DELETE, TRUNCATE ON room_occupancies FROM pms_app;
                REVOKE EXECUTE ON FUNCTION pms_sync_room_occupancy(uuid[]) FROM pms_app;
              END IF;
            END $$;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "assigned_room_from",
                table: "reservation_rooms",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "balance_override_reason",
                table: "check_out_records",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "overridden_balance",
                table: "check_out_records",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.Sql(Occupancies);
            migrationBuilder.Sql(Backfill);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS trg_reservation_rooms_occupancy_ins ON reservation_rooms;
                DROP TRIGGER IF EXISTS trg_reservation_rooms_occupancy_upd ON reservation_rooms;
                DROP TRIGGER IF EXISTS trg_reservations_occupancy ON reservations;
                DROP TRIGGER IF EXISTS trg_room_status_periods_occupancy ON room_status_periods;
                DROP FUNCTION IF EXISTS pms_room_occupancy_row();
                DROP FUNCTION IF EXISTS pms_room_occupancy_reservation();
                DROP FUNCTION IF EXISTS pms_sync_room_occupancy(uuid[]);
                DROP VIEW IF EXISTS room_occupancy_sources;
                DROP TABLE IF EXISTS room_occupancies;
                """);

            migrationBuilder.DropColumn(
                name: "assigned_room_from",
                table: "reservation_rooms");

            migrationBuilder.DropColumn(
                name: "balance_override_reason",
                table: "check_out_records");

            migrationBuilder.DropColumn(
                name: "overridden_balance",
                table: "check_out_records");
        }
    }
}
