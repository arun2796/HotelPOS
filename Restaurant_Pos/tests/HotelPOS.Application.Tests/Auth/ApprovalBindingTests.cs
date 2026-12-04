using HotelPOS.Application.Features.Billing;
using HotelPOS.Application.Features.Security;
using HotelPOS.Application.Features.Security.Commands;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Auth;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HotelPOS.Application.Tests.Auth;

// Phase 19 (Phase 12 test debt): an approval token belongs to who asked for it, the terminal they asked from and, when named, the entity;
// a mismatch is refused without spending the token; and Admin has no shortcut around the permission rows (SEC-003, SEC-006).
public class ApprovalBindingTests : DatabaseTestBase
{
    private static readonly Guid TerminalOne = Guid.NewGuid();
    private static readonly Guid TerminalTwo = Guid.NewGuid();

    public ApprovalBindingTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    private async Task<string> IssueAsync(int? entityId, string action = ApprovalActions.Void)
    {
        var issued = await SendAsync(new IssueApprovalTokenCommand(new ApprovalTokenRequest
        {
            ApproverUsername = "mgr", ApproverPassword = "Pass@1234", ActionType = action, EntityId = entityId,
        }));
        issued.IsSuccess.Should().BeTrue(issued.Error?.Message);
        return issued.Value.Token;
    }

    [Fact]
    public async Task ATokenIsBoundToItsRequesterAndTerminal_AndAWrongUseDoesNotSpendIt()
    {
        await CreateUserAsync("mgr", "Pass@1234", Roles.Manager);
        var cashier = await CreateUserAsync("cash", "Pass@1234", Roles.Cashier);
        var other = await CreateUserAsync("cash2", "Pass@1234", Roles.Cashier);
        CurrentUser.SignIn(cashier.Id, "cash", Roles.Cashier);
        CurrentUser.DeviceId = TerminalOne;
        var token = await IssueAsync(entityId: null);
        var tokens = Get<ApprovalTokens>();

        (await tokens.ValidateAsync(token, ApprovalActions.Void, other.Id, TerminalOne)).Error!.Code.Should().Be(ErrorCodes.ApprovalInvalid, "another cashier cannot spend it");
        (await tokens.ValidateAsync(token, ApprovalActions.Void, cashier.Id, TerminalTwo)).Error!.Code.Should().Be(ErrorCodes.ApprovalInvalid, "another terminal cannot spend it");
        var rightful = await tokens.ValidateAsync(token, ApprovalActions.Void, cashier.Id, TerminalOne);
        var again = await tokens.ValidateAsync(token, ApprovalActions.Void, cashier.Id, TerminalOne);

        rightful.IsSuccess.Should().BeTrue("the failed attempts did not spend the token");
        again.Error!.Code.Should().Be(ErrorCodes.ApprovalInvalid, "a token is single use");
    }

    [Fact]
    public async Task ATokenForOneBill_CannotBeSpentOnAnother()
    {
        await CreateUserAsync("mgr", "Pass@1234", Roles.Manager);
        var cashier = await CreateUserAsync("cash", "Pass@1234", Roles.Cashier);
        CurrentUser.SignIn(cashier.Id, "cash", Roles.Cashier);
        CurrentUser.DeviceId = TerminalOne;
        var token = await IssueAsync(entityId: 12);
        var tokens = Get<ApprovalTokens>();

        (await tokens.ValidateAsync(token, ApprovalActions.Void, cashier.Id, TerminalOne, entityId: 13)).Error!.Code.Should().Be(ErrorCodes.ApprovalInvalid);
        (await tokens.ValidateAsync(token, ApprovalActions.Void, cashier.Id, TerminalOne, entityId: null)).IsFailure.Should().BeTrue("a token that names a bill is not a blanket approval");
        (await tokens.ValidateAsync(token, ApprovalActions.Void, cashier.Id, TerminalOne, entityId: 12)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task AnAdminWithoutThePermissionRow_CannotApprove_ButTheSameAdminWithItCan()
    {
        var admin = await AdminIdAsync();
        var cashier = await CreateUserAsync("cash", "Pass@1234", Roles.Cashier);
        CurrentUser.SignIn(cashier.Id, "cash", Roles.Cashier);
        var approvals = Get<ManagerApprovals>();
        var credentials = new ManagerApprovalDto { ApproverUsername = "admin", ApproverPassword = DatabaseFixture.AdminPassword };

        (await approvals.ApproveAsync(credentials, ApprovalActions.Void, "a void")).IsSuccess.Should().BeTrue("the seeded Admin holds billing.void");
        var adminRole = await QueryAsync(db => db.Roles.Where(r => r.Name == Roles.Admin).Select(r => r.Id).SingleAsync());
        await QueryAsync(db => db.RolePermissions.Where(p => p.RoleId == adminRole && p.Permission == Permissions.BillingVoid).ExecuteDeleteAsync());

        await using var fresh = Fixture.Services.CreateAsyncScope();
        var withoutRow = await fresh.ServiceProvider.GetRequiredService<ManagerApprovals>().ApproveAsync(credentials, ApprovalActions.Void, "a void");

        withoutRow.IsFailure.Should().BeTrue("Phase 12 removed the Admin shortcut: the row decides, not the role name");
        withoutRow.Error!.Code.Should().Be(ErrorCodes.ApprovalInvalid);
        admin.Should().BeGreaterThan(0);
    }
}
