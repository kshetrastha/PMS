using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Pms.Web.ApiClients;

namespace Pms.Web.Infrastructure;

public static class ControllerExtensions
{
    /// <summary>
    /// Copy the API's validation ProblemDetails (field => messages) into ModelState so the Razor form shows them inline.
    /// Errors without a field (conflicts, business rules) go to the form-level summary.
    /// </summary>
    public static void AddApiErrors(this ModelStateDictionary modelState, ApiProblem problem, string? prefix = null)
    {
        if (problem.Errors is { Count: > 0 })
        {
            foreach (var (field, messages) in problem.Errors)
            {
                var key = string.IsNullOrEmpty(field) ? string.Empty : string.IsNullOrEmpty(prefix) ? field : $"{prefix}.{field}";
                foreach (var message in messages) modelState.AddModelError(key, message);
            }
            return;
        }
        modelState.AddModelError(string.Empty, problem.Message);
    }

    /// <summary>Re-render a modal form with errors. 422 tells site.js to swap the modal body instead of toasting.</summary>
    public static PartialViewResult InvalidModalForm(this Controller controller, string viewName, object model)
    {
        controller.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        return controller.PartialView(viewName, model);
    }

    public static JsonResult ModalSaved(this Controller controller, string message) =>
        controller.Json(new { success = true, message });

    public const string FlashKey = "pms.flash";

    /// <summary>Show a success toast on the next full page (post-redirect-get).</summary>
    public static void Flash(this Controller controller, string message) => controller.TempData[FlashKey] = message;

    /// <summary>
    /// Standard handling of a failed API command in a modal form: validation/business errors re-render the form;
    /// 401/403/404/5xx are thrown to <see cref="ApiExceptionFilter"/>.
    /// </summary>
    public static bool TryAddFormErrors<T>(this ModelStateDictionary modelState, ApiResult<T> result)
    {
        if (result.IsSuccess) return false;
        if ((int)result.StatusCode is 400 or 409 or 422)
        {
            modelState.AddApiErrors(result.Problem!);
            return true;
        }
        if ((int)result.StatusCode == 429)
        {
            modelState.AddModelError(string.Empty, "Too many attempts. Wait a minute and try again.");
            return true;
        }
        _ = result.Value; // throws ApiException
        return true;
    }
}

public static class HttpRequestExtensions
{
    public static bool IsAjax(this HttpRequest request) =>
        string.Equals(request.Headers.XRequestedWith, "XMLHttpRequest", StringComparison.OrdinalIgnoreCase);
}
