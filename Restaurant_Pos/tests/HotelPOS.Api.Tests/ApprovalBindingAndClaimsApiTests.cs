using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using HotelPOS.Api.Tests.Support;
using HotelPOS.Contracts.Auth;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Security;
using HotelPOS.Contracts.Users;

namespace HotelPOS.Api.Tests;

// Phase 19 (SEC-006 and SEC-002, Phase 12): approval tokens belong to their requester, terminal and entity; role changes reach a signed-in
// user's very next call (the access cache is busted, the 30 s TTL is only the upper bound).
public class ApprovalBindingAndClaimsApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public ApprovalBindingAndClaimsApiTests(ApiFactory factory)
    {
        _factory = factory;
    }

    // A user signed in on a named terminal (no shift: a cashier holds one shift at a time and a discount needs none).
    private async Task<HttpClient> TerminalAsync(string user, string terminal)
    {
        var login = await _factory.LoginAsync(user, ApiFactory.DemoPassword, terminal);
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);
        return client;
    }

    private async Task<string> TokenAsync(HttpClient requester, int? entityId, string approver = "manager1", string password = ApiFactory.DemoPassword, string action = ApprovalActions.Discount)
    {
        var response = await requester.PostAsJsonAsync("/api/auth/approval", new ApprovalTokenRequest
        {
            ApproverUsername = approver,
            ApproverPassword = password,
            ActionType = action,
            EntityId = entityId,
        }, PosJson.Options);
        var envelope = await response.ReadEnvelopeAsync<ApprovalTokenResponse>();
        envelope.Success.Should().BeTrue(envelope.Message);
        return envelope.Data!.Token;
    }

    // 15 % is above the cashier's 10 % cap, so it needs an approval.
    private static Task<HttpResponseMessage> DiscountAsync(HttpClient client, BillDetailDto bill, string token) =>
        client.PutAsJsonAsync($"/api/billing/{bill.Id}/discount", new ApplyDiscountRequest
        {
            Type = DiscountType.Percentage,
            Value = 15,
            Reason = "Regular guest",
            Approval = new ManagerApprovalDto { ApprovalToken = token },
            RowVersion = bill.RowVersion,
        }, PosJson.Options);

    private static async Task<string?> CodeOfAsync(HttpResponseMessage response) =>
        (await response.ReadEnvelopeAsync<object>()).Errors.FirstOrDefault()?.Code;

    [Fact]
    public async Task IssuingAnApprovalToken_NeedsASignedInRequester()
    {
        using var anonymous = _factory.CreateClient();

        var response = await anonymous.PostAsJsonAsync("/api/auth/approval", new ApprovalTokenRequest
        {
            ApproverUsername = "manager1",
            ApproverPassword = ApiFactory.DemoPassword,
            ActionType = ApprovalActions.Discount,
        }, PosJson.Options);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "Phase 12 SEC-006: the endpoint is no longer anonymous");
    }

    [Fact]
    public async Task ATokenBoundToBillA_IsRefusedOnBillB_WithoutBeingSpent_AndStillWorksOnBillA()
    {
        var cashier = await TerminalAsync("cashier1", "APPR-ENTITY");
        var billA = await ApiScenario.BillForAsync(_factory, "T04");
        var billB = await ApiScenario.BillForAsync(_factory, "T05");
        var token = await TokenAsync(cashier, billA.Id);

        var wrongBill = await DiscountAsync(cashier, billB, token);
        wrongBill.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await CodeOfAsync(wrongBill)).Should().Be(ErrorCodes.ApprovalInvalid);

        var rightBill = await DiscountAsync(cashier, billA, token);
        rightBill.StatusCode.Should().Be(HttpStatusCode.OK, "the wrong use did not spend the token");
        (await rightBill.ReadEnvelopeAsync<BillDetailDto>()).Data!.DiscountAmount.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task ATokenWithoutAnEntity_StillFollowsTheRequester_AndAnotherUserCannotSpendIt()
    {
        var cashier = await TerminalAsync("cashier1", "APPR-USER");
        var bill = await ApiScenario.BillForAsync(_factory, "T06");
        var token = await TokenAsync(cashier, entityId: null);

        // A second cashier (same 10 % cap, so the token is really needed) tries to spend the first cashier's token.
        var admin = await _factory.CreateAuthenticatedClientAsync("admin", ApiFactory.AdminPassword);
        var other = "cashier_x" + Guid.NewGuid().ToString("N")[..5];
        (await admin.PostAsJsonAsync("/api/users", new CreateUserRequest
        {
            Username = other,
            DisplayName = "Second Cashier",
            Password = "Password123",
            Roles = new[] { Roles.Cashier },
            MustChangePassword = false,
        }, PosJson.Options)).StatusCode.Should().Be(HttpStatusCode.Created);
        var otherLogin = await _factory.LoginAsync(other, "Password123", "APPR-USER");
        using var thief = _factory.CreateClient();
        thief.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", otherLogin.AccessToken);

        var stolen = await DiscountAsync(thief, bill, token);
        stolen.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await CodeOfAsync(stolen)).Should().Be(ErrorCodes.ApprovalInvalid);

        (await DiscountAsync(cashier, bill, token)).StatusCode.Should().Be(HttpStatusCode.OK, "the rightful holder can still use it");
    }

    [Fact]
    public async Task ATokenIssuedOnOneTerminal_IsRefusedFromAnotherTerminalOfTheSameUser()
    {
        var counterOne = await TerminalAsync("cashier1", "APPR-TERM-1");
        var counterTwo = await TerminalAsync("cashier1", "APPR-TERM-2");
        var bill = await ApiScenario.BillForAsync(_factory, "T07");
        var token = await TokenAsync(counterOne, bill.Id);

        var elsewhere = await DiscountAsync(counterTwo, bill, token);
        elsewhere.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await CodeOfAsync(elsewhere)).Should().Be(ErrorCodes.ApprovalInvalid);

        (await DiscountAsync(counterOne, bill, token)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task WrongApprovalPasswords_PauseApprovalsForThatUser_ButNeverTheirLogin()
    {
        var admin = await _factory.CreateAuthenticatedClientAsync("admin", ApiFactory.AdminPassword);
        var approver = "approver_" + Guid.NewGuid().ToString("N")[..6];
        (await admin.PostAsJsonAsync("/api/users", new CreateUserRequest
        {
            Username = approver,
            DisplayName = "Approver",
            Password = "Password123",
            Roles = new[] { Roles.Manager },
            MustChangePassword = false,
        }, PosJson.Options)).StatusCode.Should().Be(HttpStatusCode.Created);
        var cashier = await _factory.CreateAuthenticatedClientAsync("cashier1", ApiFactory.DemoPassword);

        for (var i = 0; i < 5; i++)
        {
            var wrong = await cashier.PostAsJsonAsync("/api/auth/approval", new ApprovalTokenRequest
            {
                ApproverUsername = approver,
                ApproverPassword = "wrong-password-" + i,
                ActionType = ApprovalActions.Discount,
            }, PosJson.Options);
            wrong.StatusCode.Should().Be(HttpStatusCode.Conflict);
        }

        var paused = await cashier.PostAsJsonAsync("/api/auth/approval", new ApprovalTokenRequest
        {
            ApproverUsername = approver,
            ApproverPassword = "Password123",
            ActionType = ApprovalActions.Discount,
        }, PosJson.Options);
        paused.StatusCode.Should().Be(HttpStatusCode.Forbidden, "ACCOUNT_LOCKED applies to approvals only");
        (await CodeOfAsync(paused)).Should().Be(ErrorCodes.AccountLocked);

        (await _factory.LoginAsync(approver, "Password123")).AccessToken.Should().NotBeNullOrEmpty("the approver's login is not locked by wrong approval passwords");
    }

    // SEC-002: a role-permission change applies to the next call of a user who is already signed in; it does not wait for the cache TTL.
    [Fact]
    public async Task ARolePermissionChange_AppliesToTheNextCall_OfAUserAlreadySignedIn_AndIsTakenBackTheSameWay()
    {
        var admin = await _factory.CreateAuthenticatedClientAsync("admin", ApiFactory.AdminPassword);
        var roles = (await (await admin.GetAsync("/api/roles/permissions")).ReadEnvelopeAsync<IReadOnlyList<RolePermissionsDto>>()).Data!;
        var waiterRole = roles.Single(r => r.RoleName == Roles.Waiter);
        var user = "claims_" + Guid.NewGuid().ToString("N")[..6];
        (await admin.PostAsJsonAsync("/api/users", new CreateUserRequest
        {
            Username = user,
            DisplayName = "Claims Test",
            Password = "Password123",
            Roles = new[] { Roles.Waiter },
            MustChangePassword = false,
        }, PosJson.Options)).StatusCode.Should().Be(HttpStatusCode.Created);
        var login = await _factory.LoginAsync(user, "Password123");
        using var session = _factory.CreateClient();
        session.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);

        (await session.GetAsync("/api/kitchen/monitoring")).StatusCode.Should().Be(HttpStatusCode.Forbidden, "reports.view is not a waiter permission");

        async Task SetAsync(IReadOnlyList<string> permissions) =>
            (await admin.PutAsJsonAsync($"/api/roles/{waiterRole.RoleId}/permissions", new UpdateRolePermissionsRequest { Permissions = permissions }, PosJson.Options))
                .StatusCode.Should().Be(HttpStatusCode.OK);

        try
        {
            await SetAsync(waiterRole.Permissions.Append(Permissions.ReportsView).ToList());
            (await session.GetAsync("/api/kitchen/monitoring")).StatusCode.Should().Be(HttpStatusCode.OK, "the token still says Waiter, the server says Waiter + reports.view");
            (await session.GetFromJsonAsync<ApiResponse<CurrentUserDto>>("/api/auth/me", PosJson.Options))!.Data!.Permissions.Should().Contain(Permissions.ReportsView);
        }
        finally
        {
            await SetAsync(waiterRole.Permissions);
        }

        (await session.GetAsync("/api/kitchen/monitoring")).StatusCode.Should().Be(HttpStatusCode.Forbidden, "taking the permission back is as immediate");
    }

    [Fact]
    public async Task AUsersRoleChange_AppliesToTheNextCall_AndRevokesWhatTheOldRoleAllowed()
    {
        var admin = await _factory.CreateAuthenticatedClientAsync("admin", ApiFactory.AdminPassword);
        var user = "rolechg_" + Guid.NewGuid().ToString("N")[..6];
        var created = (await (await admin.PostAsJsonAsync("/api/users", new CreateUserRequest
        {
            Username = user,
            DisplayName = "Role Change",
            Password = "Password123",
            Roles = new[] { Roles.Manager },
            MustChangePassword = false,
        }, PosJson.Options)).ReadEnvelopeAsync<UserDto>()).Data!;
        var login = await _factory.LoginAsync(user, "Password123");
        using var session = _factory.CreateClient();
        session.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);
        (await session.GetAsync("/api/kitchen/monitoring")).StatusCode.Should().Be(HttpStatusCode.OK);

        // The sign-in above changed the row (last login): the update needs its current version.
        var current = (await (await admin.GetAsync($"/api/users/{created.Id}")).ReadEnvelopeAsync<UserDto>()).Data!;
        var update = await admin.PutAsJsonAsync($"/api/users/{created.Id}", new UpdateUserRequest
        {
            DisplayName = created.DisplayName,
            Roles = new[] { Roles.Waiter },
            RowVersion = current.RowVersion,
        }, PosJson.Options);
        update.StatusCode.Should().Be(HttpStatusCode.OK);

        (await session.GetAsync("/api/kitchen/monitoring")).StatusCode.Should().Be(HttpStatusCode.Forbidden, "the unexpired manager token no longer opens manager routes");
    }
}
