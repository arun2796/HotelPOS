using System.IO;
using System.Net.Sockets;
using System.Printing;
using HotelPOS.Contracts.Print;

namespace HotelPOS.Desktop.Services.Printing;

public enum PrinterState
{
    // The printer answered the connection but does not report status (most cheap thermal printers), or it was not asked.
    Unknown = 0,
    Online = 1,
    PaperOut = 2,
    CoverOpen = 3,
    Offline = 4,
}

public sealed record PrinterStatus(PrinterState State, string Message)
{
    // Usable for printing: reachable and no known fault.
    public bool IsUsable => State is PrinterState.Online or PrinterState.Unknown;

    public static PrinterStatus Of(PrinterState state) => new(state, Describe(state));

    public static string Describe(PrinterState state) => state switch
    {
        PrinterState.Online => "Ready",
        PrinterState.PaperOut => "Out of paper",
        PrinterState.CoverOpen => "Cover open",
        PrinterState.Offline => "Not reachable or switched off",
        _ => "Connected (status not reported)",
    };
}

// PRN-004: asks a printer how it is, so "Printed" no longer only means "the bytes were accepted".
public interface IPrinterStatusProbe
{
    Task<PrinterStatus> ProbeAsync(PrinterProfile profile, CancellationToken cancellationToken = default);
}

// Network printers: ESC/POS real-time status (DLE EOT n) over the same TCP connection: n=1 printer, 2 offline cause, 4 paper roll sensor.
// A printer that does not answer within the short read timeout is "Unknown" (it was reachable), never "Offline".
// Spooler printers (raw or Windows driver): the Windows print queue flags (offline, paper out, door open).
public sealed class PrinterStatusProbe : IPrinterStatusProbe
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromMilliseconds(700);

    public Task<PrinterStatus> ProbeAsync(PrinterProfile profile, CancellationToken cancellationToken = default) =>
        profile.Kind == PrinterKind.Network ? ProbeNetworkAsync(profile, cancellationToken) : Task.Run(() => ProbeSpooler(profile), cancellationToken);

    private static async Task<PrinterStatus> ProbeNetworkAsync(PrinterProfile profile, CancellationToken cancellationToken)
    {
        using var client = new TcpClient { NoDelay = true };
        try
        {
            using (var connect = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                connect.CancelAfter(ConnectTimeout);
                await client.ConnectAsync(profile.Host, profile.Port, connect.Token);
            }

            await using var stream = client.GetStream();
            var printer = await QueryAsync(stream, 1, cancellationToken);
            var offlineCause = await QueryAsync(stream, 2, cancellationToken);
            var paper = await QueryAsync(stream, 4, cancellationToken);
            return Interpret(printer, offlineCause, paper);
        }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return PrinterStatus.Of(PrinterState.Offline);
        }
    }

    // Public for the tests: status bytes in, state out. Bit meanings are those of Epson DLE EOT (Xprinter and clones follow them).
    public static PrinterStatus Interpret(byte? printer, byte? offlineCause, byte? paper)
    {
        if (paper is { } p && (p & 0x60) != 0)
        {
            return PrinterStatus.Of(PrinterState.PaperOut);
        }

        if (offlineCause is { } o && ((o & 0x04) != 0 || (o & 0x20) != 0))
        {
            return (o & 0x04) != 0 ? PrinterStatus.Of(PrinterState.CoverOpen) : PrinterStatus.Of(PrinterState.PaperOut);
        }

        if (printer is { } s && (s & 0x08) != 0)
        {
            return PrinterStatus.Of(PrinterState.Offline);
        }

        return printer is null && offlineCause is null && paper is null ? PrinterStatus.Of(PrinterState.Unknown) : PrinterStatus.Of(PrinterState.Online);
    }

    private static async Task<byte?> QueryAsync(NetworkStream stream, byte n, CancellationToken cancellationToken)
    {
        try
        {
            await stream.WriteAsync(new byte[] { 0x10, 0x04, n }, cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ReadTimeout);
            var buffer = new byte[1];
            return await stream.ReadAsync(buffer, timeout.Token) == 1 ? buffer[0] : null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private static PrinterStatus ProbeSpooler(PrinterProfile profile)
    {
        try
        {
            using var server = new LocalPrintServer();
            using var queue = string.IsNullOrWhiteSpace(profile.PrinterName)
                ? LocalPrintServer.GetDefaultPrintQueue()
                : server.GetPrintQueue(profile.PrinterName);
            queue.Refresh();
            var flags = queue.QueueStatus;
            if ((flags & PrintQueueStatus.PaperOut) != 0)
            {
                return PrinterStatus.Of(PrinterState.PaperOut);
            }

            if ((flags & PrintQueueStatus.DoorOpen) != 0)
            {
                return PrinterStatus.Of(PrinterState.CoverOpen);
            }

            return (flags & (PrintQueueStatus.Offline | PrintQueueStatus.NotAvailable)) != 0 ? PrinterStatus.Of(PrinterState.Offline) : PrinterStatus.Of(PrinterState.Online);
        }
        catch (Exception ex) when (ex is PrintSystemException or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            return PrinterStatus.Of(PrinterState.Offline);
        }
    }
}
