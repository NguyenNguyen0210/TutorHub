using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.Authentication;

/// <summary>Check current privileges before sensitive actions, including idempotent replays.</summary>
internal sealed class SensitiveOperationFilter(IAppDbContext db) : IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var http = context.HttpContext;
        var metadata = context.ActionDescriptor.EndpointMetadata;
        if (metadata.OfType<IAllowAnonymous>().Any() || !metadata.OfType<IAuthorizeData>().Any())
            return;

        var controller = context.ActionDescriptor.RouteValues["controller"];
        var sensitiveRead = controller is "Wallets" or "Transactions" or "Payments" or "Disputes" or "Media" or "Conversations"
            || controller?.StartsWith("Admin", StringComparison.Ordinal) == true
            || http.User.IsInRole(nameof(UserRole.Admin));
        if (!sensitiveRead && (HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method)
            || controller is "Notifications" or "Wishlist"))
            return;

        if (!Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id))
        {
            context.Result = new UnauthorizedResult();
            return;
        }

        var account = await db.Users.AsNoTracking().Where(user => user.Id == id)
            .Select(user => new { user.Status, user.Role })
            .SingleOrDefaultAsync(http.RequestAborted);
        if (account == null || account.Status != AccountStatus.Active || !http.User.IsInRole(account.Role.ToString()))
            context.Result = new ForbidResult();
    }
}
