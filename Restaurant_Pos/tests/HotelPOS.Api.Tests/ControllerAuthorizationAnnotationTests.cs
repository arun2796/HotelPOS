using System.Reflection;
using HotelPOS.Api.Tests.Support;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace HotelPOS.Api.Tests;

// Phase 19 (SEC-003, Phase 12): the reflection net under AuthorizationMatrixTests. The matrix says who may call what; these say how the
// answer is declared, so a new action cannot slip in unguarded or guarded by a role NAME (role names are not permissions since Phase 12:
// an administrator edits what a role may do, so a gate on the name would ignore that edit).
public class ControllerAuthorizationAnnotationTests : IClassFixture<ApiFactory>
{
    // The only endpoints open to a caller who is not signed in. A new line here is a decision, not a side effect.
    private static readonly string[] AnonymousActions =
    {
        "Auth.Login", "Auth.Logout", "Auth.Refresh",
        "Branding.Get", "Branding.GetLogo", "System.Health", "System.Info", "Settings.GetPublic", "Settings.GetPublicSettings",
    };

    private readonly ApiFactory _factory;

    public ControllerAuthorizationAnnotationTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private List<ControllerActionDescriptor> Actions()
    {
        _ = _factory.Server;
        return _factory.Services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items
            .OfType<ControllerActionDescriptor>()
            .ToList();
    }

    private static string Name(ControllerActionDescriptor a) => $"{a.ControllerName}.{a.ActionName}";

    private static string Describe(ControllerActionDescriptor a) =>
        $"{Name(a)} ({string.Join("|", a.ActionConstraints?.OfType<Microsoft.AspNetCore.Mvc.ActionConstraints.HttpMethodActionConstraint>().SelectMany(c => c.HttpMethods) ?? new[] { "GET" })} {a.AttributeRouteInfo?.Template})";

    [Fact]
    public void NoControllerOrActionIsGatedByARoleName()
    {
        var offenders = Actions()
            .Where(a => a.EndpointMetadata.OfType<AuthorizeAttribute>().Any(x => !string.IsNullOrWhiteSpace(x.Roles)))
            .Select(Describe)
            .ToList();

        offenders.Should().BeEmpty("authorization is by permission policy since Phase 12 (SEC-003); [Authorize(Roles = ...)] ignores role edits");

        // The same on the source types, in case an action is not routed (so it is not in the descriptors).
        var sourceOffenders = typeof(HotelPOS.Api.Controllers.ApiControllerBase).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
            .SelectMany(t => new[] { (MemberInfo)t }.Concat(t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)))
            .Where(m => m.GetCustomAttributes<AuthorizeAttribute>(inherit: true).Any(a => !string.IsNullOrWhiteSpace(a.Roles)))
            .Select(m => $"{m.DeclaringType?.Name}.{m.Name}")
            .ToList();
        sourceOffenders.Should().BeEmpty();
    }

    [Fact]
    public void EveryRoutedAction_IsEitherAnonymousOnPurpose_OrAuthorizedByAttribute()
    {
        var unguarded = Actions()
            .Where(a => !a.EndpointMetadata.OfType<IAllowAnonymous>().Any() && !a.EndpointMetadata.OfType<IAuthorizeData>().Any())
            .Select(Describe)
            .ToList();

        unguarded.Should().BeEmpty("a controller action must say [Authorize] (class or method) or [AllowAnonymous]; relying on the fallback policy hides the decision");
    }

    [Fact]
    public void TheAnonymousEndpoints_AreExactlyTheReviewedOnes()
    {
        var anonymous = Actions()
            .Where(a => a.EndpointMetadata.OfType<IAllowAnonymous>().Any())
            .Select(Name)
            .Distinct()
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        anonymous.Should().BeSubsetOf(AnonymousActions, "a new anonymous endpoint needs a review (add it to AnonymousActions with the reason)");
        anonymous.Should().Contain(new[] { "Auth.Login", "Auth.Refresh", "Auth.Logout" });
        anonymous.Should().NotContain("Auth.Approval", "SEC-006: issuing an approval token needs a signed-in requester");
    }

    [Fact]
    public void EveryMutatingAction_RequiresMoreThanBeingSignedIn_ExceptTheReviewedSelfServiceOnes()
    {
        // A POST/PUT/DELETE guarded only by a bare [Authorize] is open to every role; each of these is meant to be.
        var selfService = new[]
        {
            "Auth.Approval", "Auth.ChangePassword", "Devices.Register", "Print.CompleteCopy",
        };

        var open = Actions()
            .Where(a => !a.EndpointMetadata.OfType<IAllowAnonymous>().Any())
            .Where(a => a.ActionConstraints?.OfType<Microsoft.AspNetCore.Mvc.ActionConstraints.HttpMethodActionConstraint>()
                .SelectMany(c => c.HttpMethods).Any(m => m is "POST" or "PUT" or "DELETE" or "PATCH") == true)
            .Where(a => a.EndpointMetadata.OfType<IAuthorizeData>().All(d => string.IsNullOrEmpty(d.Policy)))
            .Select(Name)
            .Distinct()
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        open.Should().BeSubsetOf(selfService, "a mutating action that every signed-in role may call must be a reviewed self-service action; otherwise give it a permission policy. Offenders are printed in the failure");
    }
}
