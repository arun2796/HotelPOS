using Bunit;
using FluentAssertions;
using HotelPOS.Client.Pages.Kitchen;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Kitchen;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HotelPOS.Client.Tests;

/// <summary>
/// Phase 8 / 13 (KIT-008, UIX-012): food nobody collected is outlined and flashes for a few seconds; under reduced motion the flash is a
/// plain thicker outline and every other animation is switched off.
/// </summary>
public sealed class KitchenUncollectedAndMotionTests : TestContext
{
    private static KitchenTicketDto Ready() => new()
    {
        Id = 3, TicketNumber = "1003-1-MAIN", OrderId = 3, OrderNumber = 1003, BatchNumber = 1, TableCode = "T03", WaiterName = "Asha", StationId = 1, StationCode = "MAIN",
        Status = KitchenOrderStatus.Ready, CreatedAtUtc = DateTime.UtcNow.AddMinutes(-12), ReadyAtUtc = DateTime.UtcNow.AddMinutes(-7),
        Items = new[] { new KitchenTicketItemDto { OrderItemId = 3, Name = "Paneer", Quantity = 2 } },
    };

    [Fact]
    public void ATicketNobodyCollected_IsOutlined_AndFlashesOnlyWhenTheReminderJustArrived()
    {
        Services.AddSingleton<HotelPOS.Client.Services.IClientHost>(new HotelPOS.Client.Tests.Support.FakeClientHost());
        var plain = RenderComponent<TicketCard>(p => p.Add(c => c.Ticket, Ready())).Find("article.ticket");
        var outlined = RenderComponent<TicketCard>(p => p.Add(c => c.Ticket, Ready()).Add(c => c.Uncollected, true)).Find("article.ticket");
        var flashing = RenderComponent<TicketCard>(p => p.Add(c => c.Ticket, Ready()).Add(c => c.Uncollected, true).Add(c => c.Flash, true)).Find("article.ticket");

        plain.ClassList.Should().NotContain("uncollected").And.NotContain("flash");
        outlined.ClassList.Should().Contain("uncollected").And.NotContain("flash");
        flashing.ClassList.Should().Contain("uncollected").And.Contain("flash");
    }

    private static string Css(string file)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "HotelPOS.Client.Shared", "wwwroot", "css", file)))
        {
            dir = dir.Parent;
        }

        return File.ReadAllText(Path.Combine(dir!.FullName, "src", "HotelPOS.Client.Shared", "wwwroot", "css", file));
    }

    [Fact]
    public void TheFlash_HasAReducedMotionRule_ThatKeepsAStaticOutline()
    {
        var css = Css("kitchen.css");

        css.Should().Contain("@keyframes kds-uncollected-flash");
        var reduced = css[css.IndexOf("@media (prefers-reduced-motion: reduce)", StringComparison.Ordinal)..];
        reduced.Should().Contain(".ticket.uncollected.flash");
        reduced.Split('}')[0].Should().Contain("animation: none").And.Contain("box-shadow", "the outline stays, only the movement goes");
    }

    [Fact]
    public void TheGlobalReducedMotionRule_SwitchesOffEveryAnimationAndTransition()
    {
        var css = Css("tokens.css");
        var start = css.IndexOf("@media (prefers-reduced-motion: reduce)", StringComparison.Ordinal);
        start.Should().BeGreaterThan(-1);
        var block = css[start..];
        block = block[..Math.Min(block.Length, 900)];

        block.Should().Contain("--motion-fast: 0ms").And.Contain("--motion-base: 0ms");
        block.Should().Contain("animation").And.Contain("transition");
        block.Should().Contain("scroll-behavior: auto");
    }

    [Fact]
    public void EveryCssFileWithAnAnimation_HonoursReducedMotion()
    {
        foreach (var file in new[] { "app.css", "kitchen.css", "waiter.css", "tokens.css" })
        {
            var css = Css(file);
            if (css.Contains("@keyframes", StringComparison.Ordinal) || css.Contains("animation:", StringComparison.Ordinal))
            {
                css.Should().Contain("prefers-reduced-motion", $"{file} animates, so it must say what happens under reduced motion");
            }
        }
    }
}
