using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bunit;
using FluentAssertions;
using HotelPOS.Client.Pages.Kitchen;
using HotelPOS.Client.Services;
using HotelPOS.Client.Tests.Support;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Auth;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Security;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace HotelPOS.Client.Tests;

/// <summary>
/// Phase 8 / 12 (KIT-005, SEC-006): recall is a kitchen.recall permission; when the server asks for a manager (APPROVAL_REQUIRED) the
/// approval sheet opens, the manager's password goes only to api/auth/approval, and the recall is repeated with the single-use token.
/// </summary>
public sealed class KitchenRecallApprovalTests : TestContext
{
    public KitchenRecallApprovalTests() => DefaultWaitTimeout = TimeSpan.FromSeconds(15);

    private sealed class Handler : HttpMessageHandler
    {
        public string? FirstRecallCode { get; set; }

        public string? TokenCode { get; set; }

        public bool RecallWithTokenIsRefused { get; set; }

        public List<string> Calls { get; } = new();

        public List<string> Bodies { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Calls.Add($"{request.Method} {path}");
            Bodies.Add(body);

            if (request.Method == HttpMethod.Post && path == "/api/auth/approval")
            {
                return TokenCode is { } code
                    ? Refuse(code)
                    : Ok(new ApprovalTokenResponse { Token = "TOKEN-1", ApproverId = 3, ApproverUsername = "mgr", ActionType = "void", ExpiresAtUtc = DateTime.UtcNow.AddMinutes(2) });
            }

            if (request.Method == HttpMethod.Post && path.EndsWith("/recall", StringComparison.Ordinal))
            {
                var carriesToken = body.Contains("TOKEN-1", StringComparison.Ordinal);
                if (!carriesToken && FirstRecallCode is { } first)
                {
                    return Refuse(first);
                }

                if (carriesToken && RecallWithTokenIsRefused)
                {
                    return Refuse(ErrorCodes.ApprovalInvalid);
                }

                return Ok(Ticket(KitchenOrderStatus.Preparing));
            }

            object data = path switch
            {
                "/api/kitchen/orders" => new KitchenTicketListDto { Tickets = new[] { Ticket(KitchenOrderStatus.Ready) }, ServerTimeUtc = DateTime.UtcNow },
                "/api/kitchen/orders/completed" => new KitchenTicketListDto { Tickets = Array.Empty<KitchenTicketDto>(), ServerTimeUtc = DateTime.UtcNow },
                "/api/stations" => new List<StationDto> { new() { Id = 1, Name = "Main Kitchen", Code = "MAIN", IsActive = true } },
                "/api/settings" => new List<SettingDto>(),
                _ => new object(),
            };
            return Ok(data);
        }

        private static KitchenTicketDto Ticket(KitchenOrderStatus status) => new()
        {
            Id = 3, TicketNumber = "1003-1-MAIN", OrderId = 3, OrderNumber = 1003, BatchNumber = 1, TableCode = "T03", WaiterName = "Asha", StationId = 1, StationCode = "MAIN",
            Status = status, CreatedAtUtc = DateTime.UtcNow.AddMinutes(-12), ReadyAtUtc = DateTime.UtcNow.AddMinutes(-2),
            Items = new[] { new KitchenTicketItemDto { OrderItemId = 3, Name = "Paneer", Quantity = 2 } },
        };

        private static HttpResponseMessage Ok<T>(T value) =>
            new(HttpStatusCode.OK) { Content = JsonContent.Create(ApiResponse.Ok(value), options: PosJson.Options) };

        private static HttpResponseMessage Refuse(string code) =>
            new(code == ErrorCodes.AccountLocked ? HttpStatusCode.Forbidden : HttpStatusCode.UnprocessableEntity)
            {
                Content = JsonContent.Create(ApiResponse.Fail("refused", new[] { new ApiError(code, "refused") }), options: PosJson.Options),
            };
    }

    private async Task<IRenderedComponent<KitchenPage>> RenderBoardAsync(Handler handler, params string[] permissions)
    {
        var transport = Substitute.For<ISessionTransport>();
        transport.SignInAsync(Arg.Any<LoginRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResult<LoginResponse>.Ok(new LoginResponse
        {
            AccessToken = "token",
            AccessTokenExpiresAtUtc = DateTime.UtcNow.AddHours(1),
            User = new CurrentUserDto { Id = 9, Username = "kitchen1", DisplayName = "Ravi", Roles = new[] { Roles.Kitchen }, Permissions = permissions },
        }, HttpStatusCode.OK));
        var host = new FakeClientHost { ServerBase = new Uri("http://127.0.0.1:1/") };
        var auth = new WebAuthState(transport, host);
        await auth.SignInAsync("kitchen1", "x", "WEB-K", DeviceType.Kitchen);
        Services.AddSingleton<IClientHost>(host);
        Services.AddSingleton(auth);
        Services.AddSingleton<IBrowserStorage>(new FakeBrowserStorage());
        Services.AddSingleton(Substitute.For<IAlertSignal>());
        Services.AddSingleton(new WebApiClient(new HttpClient(handler), host, auth));
        Services.AddSingleton<KitchenApi>();
        Services.AddSingleton<WebRealtimeClient>();
        Services.AddSingleton<ShellState>();
        Services.AddSingleton<ToastService>();
        Services.AddSingleton<NotificationCenter>();
        Services.AddSingleton<NotificationPreferences>();
        Services.AddSingleton<NotificationRouter>();
        Services.AddSingleton<DeviceIdentity>();
        var page = RenderComponent<KitchenPage>();
        page.WaitForAssertion(() => page.FindAll("article.ticket").Should().HaveCount(1));
        return page;
    }

    private static async Task TypeReasonAndRecallAsync(IRenderedComponent<KitchenPage> page)
    {
        await page.InvokeAsync(() => page.Find("button[data-action=recall]").Click());
        page.Find("[data-testid=recall-reason]").Change("marked ready by mistake");
        await page.Find("[data-testid=confirm-recall]").ClickAsync(new MouseEventArgs());
    }

    private static string[] PostsOf(Handler handler) => handler.Calls.Where(c => c.StartsWith("POST", StringComparison.Ordinal)).ToArray();

    [Fact]
    public async Task WithoutTheRecallPermission_NoRecallButtonIsShown()
    {
        var page = await RenderBoardAsync(new Handler(), Permissions.KitchenOperate);

        page.FindAll("button[data-action=recall]").Should().BeEmpty("Phase 12: kitchen.recall is its own permission");
        await Services.GetRequiredService<WebRealtimeClient>().StopAsync();
    }

    [Fact]
    public async Task Recall_WhenNoApprovalIsNeeded_GoesThroughWithoutOpeningTheSheet()
    {
        var handler = new Handler();
        var page = await RenderBoardAsync(handler, Permissions.KitchenOperate, Permissions.KitchenRecall);

        await TypeReasonAndRecallAsync(page);

        page.WaitForAssertion(() => PostsOf(handler).Should().Equal("POST /api/kitchen/orders/3/recall"));
        page.FindAll("[data-testid=approval-message]").Should().BeEmpty();
        await Services.GetRequiredService<WebRealtimeClient>().StopAsync();
    }

    [Fact]
    public async Task Recall_TheServerAsksForAManager_TheSheetOpens_AndTheTokenCarriesTheRepeatedRecall()
    {
        var handler = new Handler { FirstRecallCode = ErrorCodes.ApprovalRequired };
        var page = await RenderBoardAsync(handler, Permissions.KitchenOperate, Permissions.KitchenRecall);

        await TypeReasonAndRecallAsync(page);

        page.WaitForAssertion(() => page.Find("[data-testid=approval-message]").TextContent.Should().Contain("recalling 1003-1-MAIN"));
        page.Find("[data-testid=approval-submit]").HasAttribute("disabled").Should().BeTrue("no manager typed yet");
        page.Find("[data-testid=approval-user]").Input("mgr");
        page.Find("[data-testid=approval-password]").Input("secret-pw");
        await page.Find("[data-testid=approval-submit]").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => PostsOf(handler).Should().Equal(
            "POST /api/kitchen/orders/3/recall", "POST /api/auth/approval", "POST /api/kitchen/orders/3/recall"));
        var tokenCall = JsonSerializer.Deserialize<ApprovalTokenRequest>(handler.Bodies[handler.Calls.IndexOf("POST /api/auth/approval")], PosJson.Options)!;
        tokenCall.ApproverUsername.Should().Be("mgr");
        tokenCall.ApproverPassword.Should().Be("secret-pw");
        var repeated = handler.Bodies[handler.Calls.LastIndexOf("POST /api/kitchen/orders/3/recall")];
        repeated.Should().Contain("TOKEN-1", "the repeated recall carries the manager's token");
        repeated.Should().NotContain("secret-pw", "the password goes only to api/auth/approval");
        page.WaitForAssertion(() => page.FindAll("[data-testid=approval-message]").Should().BeEmpty("the sheet closes once the recall went through"));
        await Services.GetRequiredService<WebRealtimeClient>().StopAsync();
    }

    [Fact]
    public async Task Recall_AWrongManagerPassword_KeepsTheSheetOpen_WithAMessage_AndRecallsNothing()
    {
        var handler = new Handler { FirstRecallCode = ErrorCodes.ApprovalRequired, TokenCode = ErrorCodes.Unauthenticated };
        var page = await RenderBoardAsync(handler, Permissions.KitchenOperate, Permissions.KitchenRecall);
        await TypeReasonAndRecallAsync(page);
        page.WaitForAssertion(() => page.FindAll("[data-testid=approval-user]").Should().HaveCount(1));

        page.Find("[data-testid=approval-user]").Input("mgr");
        page.Find("[data-testid=approval-password]").Input("wrong");
        await page.Find("[data-testid=approval-submit]").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => page.Find("[data-testid=approval-error]").TextContent.Should().Contain("not accepted"));
        PostsOf(handler).Should().Equal("POST /api/kitchen/orders/3/recall", "POST /api/auth/approval");
        await Services.GetRequiredService<WebRealtimeClient>().StopAsync();
    }

    [Fact]
    public async Task Recall_ALockedApprover_IsToldSo()
    {
        var handler = new Handler { FirstRecallCode = ErrorCodes.ApprovalRequired, TokenCode = ErrorCodes.AccountLocked };
        var page = await RenderBoardAsync(handler, Permissions.KitchenOperate, Permissions.KitchenRecall);
        await TypeReasonAndRecallAsync(page);
        page.WaitForAssertion(() => page.FindAll("[data-testid=approval-user]").Should().HaveCount(1));

        page.Find("[data-testid=approval-user]").Input("mgr");
        page.Find("[data-testid=approval-password]").Input("x");
        await page.Find("[data-testid=approval-submit]").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => page.Find("[data-testid=approval-error]").TextContent.Should().Contain("locked"));
        await Services.GetRequiredService<WebRealtimeClient>().StopAsync();
    }

    [Fact]
    public async Task Recall_ATokenTheServerRefusesForThisAction_StaysInTheSheet()
    {
        var handler = new Handler { FirstRecallCode = ErrorCodes.ApprovalRequired, RecallWithTokenIsRefused = true };
        var page = await RenderBoardAsync(handler, Permissions.KitchenOperate, Permissions.KitchenRecall);
        await TypeReasonAndRecallAsync(page);
        page.WaitForAssertion(() => page.FindAll("[data-testid=approval-user]").Should().HaveCount(1));

        page.Find("[data-testid=approval-user]").Input("mgr");
        page.Find("[data-testid=approval-password]").Input("pw");
        await page.Find("[data-testid=approval-submit]").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => page.Find("[data-testid=approval-error]").TextContent.Should().Contain("Ask a manager who may approve it"));
        await Services.GetRequiredService<WebRealtimeClient>().StopAsync();
    }

    [Fact]
    public async Task Recall_CancellingTheApprovalSheet_RecallsNothingMore()
    {
        var handler = new Handler { FirstRecallCode = ErrorCodes.ApprovalRequired };
        var page = await RenderBoardAsync(handler, Permissions.KitchenOperate, Permissions.KitchenRecall);
        await TypeReasonAndRecallAsync(page);
        page.WaitForAssertion(() => page.FindAll("[data-testid=approval-user]").Should().HaveCount(1));

        await page.InvokeAsync(() => page.FindAll("[role=dialog] button").Single(b => b.TextContent.Trim() == "Cancel").Click());

        page.FindAll("[data-testid=approval-user]").Should().BeEmpty();
        PostsOf(handler).Should().Equal("POST /api/kitchen/orders/3/recall");
        await Services.GetRequiredService<WebRealtimeClient>().StopAsync();
    }
}
