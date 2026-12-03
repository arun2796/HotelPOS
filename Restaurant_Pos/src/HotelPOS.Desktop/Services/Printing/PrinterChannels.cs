using System.IO;
using System.Net.Sockets;
using System.Printing;
using System.Runtime.InteropServices;
using System.Windows.Documents;
using System.Windows.Xps;
using HotelPOS.Contracts.Print;

namespace HotelPOS.Desktop.Services.Printing;

public interface IEscPosChannel
{
    Task SendAsync(byte[] data, PrinterProfile profile, CancellationToken cancellationToken);
}

public interface IWindowsPrinterChannel
{
    Task PrintAsync(object document, PrinterProfile profile, int copies, CancellationToken cancellationToken);

    IReadOnlyList<string> InstalledPrinters();
}

// PRN-004: the connect phase and the write phase have their own timeouts. A failure before the first byte left this PC is a plain
// PrintException (safe to retry on its own); a failure after bytes were handed to the printer throws PrintUncertainException, because the
// printer may already have printed part or all of it and a blind resend would give the kitchen a second ticket.
public sealed class NetworkPrinterChannel : IEscPosChannel
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(10);
    private const int ChunkSize = 1024;

    public async Task SendAsync(byte[] data, PrinterProfile profile, CancellationToken cancellationToken)
    {
        using var client = new TcpClient { NoDelay = true };
        try
        {
            using (var connect = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                connect.CancelAfter(ConnectTimeout);
                await client.ConnectAsync(profile.Host, profile.Port, connect.Token);
            }
        }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new PrintException($"Printer {profile.Host}:{profile.Port} did not answer. Check that it is on and connected to the network.", ex);
        }

        var written = 0;
        try
        {
            await using var stream = client.GetStream();
            using var write = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            write.CancelAfter(WriteTimeout);
            while (written < data.Length)
            {
                var count = Math.Min(ChunkSize, data.Length - written);
                await stream.WriteAsync(data.AsMemory(written, count), write.Token);
                written += count;
            }

            await stream.FlushAsync(write.Token);
        }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            if (written == 0)
            {
                throw new PrintException($"Printer {profile.Host}:{profile.Port} did not accept the data. Check that it is on and has paper.", ex);
            }

            throw new PrintUncertainException(
                $"The connection to printer {profile.Host}:{profile.Port} dropped while printing. Part of the document may have come out; check the printer before printing it again.", ex);
        }
    }
}

// Sends raw bytes through the Windows spooler ("Generic / Text Only" driver), so USB thermal printers need no port name.
public sealed class RawPrinterChannel : IEscPosChannel
{
    public Task SendAsync(byte[] data, PrinterProfile profile, CancellationToken cancellationToken) =>
        Task.Run(() => Send(data, profile.PrinterName), cancellationToken);

    private static void Send(byte[] data, string printerName)
    {
        if (!NativeMethods.OpenPrinter(printerName, out var printer, IntPtr.Zero))
        {
            throw new PrintException($"Printer \"{printerName}\" was not found on this PC.", new System.ComponentModel.Win32Exception());
        }

        try
        {
            var info = new NativeMethods.DocInfo { DocName = "HotelPOS", DataType = "RAW" };
            if (NativeMethods.StartDocPrinter(printer, 1, ref info) == 0)
            {
                throw new PrintException($"Printer \"{printerName}\" refused the document.", new System.ComponentModel.Win32Exception());
            }

            try
            {
                NativeMethods.StartPagePrinter(printer);
                var buffer = Marshal.AllocHGlobal(data.Length);
                try
                {
                    Marshal.Copy(data, 0, buffer, data.Length);
                    if (!NativeMethods.WritePrinter(printer, buffer, data.Length, out var written) || written != data.Length)
                    {
                        throw new PrintException($"Printer \"{printerName}\" did not accept all the data.", new System.ComponentModel.Win32Exception());
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                    NativeMethods.EndPagePrinter(printer);
                }
            }
            finally
            {
                NativeMethods.EndDocPrinter(printer);
            }
        }
        finally
        {
            NativeMethods.ClosePrinter(printer);
        }
    }

    private static class NativeMethods
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct DocInfo
        {
            [MarshalAs(UnmanagedType.LPWStr)]
            public string DocName;

            [MarshalAs(UnmanagedType.LPWStr)]
            public string? OutputFile;

            [MarshalAs(UnmanagedType.LPWStr)]
            public string DataType;
        }

        [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool OpenPrinter(string printerName, out IntPtr printer, IntPtr defaults);

        [DllImport("winspool.drv", EntryPoint = "ClosePrinter", SetLastError = true, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool ClosePrinter(IntPtr printer);

        [DllImport("winspool.drv", EntryPoint = "StartDocPrinterW", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int StartDocPrinter(IntPtr printer, int level, ref DocInfo docInfo);

        [DllImport("winspool.drv", EntryPoint = "EndDocPrinter", SetLastError = true, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool EndDocPrinter(IntPtr printer);

        [DllImport("winspool.drv", EntryPoint = "StartPagePrinter", SetLastError = true, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool StartPagePrinter(IntPtr printer);

        [DllImport("winspool.drv", EntryPoint = "EndPagePrinter", SetLastError = true, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool EndPagePrinter(IntPtr printer);

        [DllImport("winspool.drv", EntryPoint = "WritePrinter", SetLastError = true, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool WritePrinter(IntPtr printer, IntPtr bytes, int count, out int written);
    }
}

public sealed class WindowsPrinterChannel : IWindowsPrinterChannel
{
    private readonly FlowDocumentRenderer _renderer;

    public WindowsPrinterChannel(FlowDocumentRenderer renderer)
    {
        _renderer = renderer;
    }

    // WPF printing needs an STA thread; a private one keeps the UI free and works from the background queue.
    public Task PrintAsync(object document, PrinterProfile profile, int copies, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                Print(document, profile, copies);
                completion.SetResult();
            }
            catch (Exception ex)
            {
                completion.SetException(ex is PrintException ? ex : new PrintException($"Windows printer \"{profile.PrinterName}\" failed: {ex.Message}", ex));
            }
        })
        {
            IsBackground = true,
            Name = "HotelPOS print",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task.WaitAsync(cancellationToken);
    }

    public IReadOnlyList<string> InstalledPrinters()
    {
        try
        {
            using var server = new LocalPrintServer();
            return server.GetPrintQueues(new[] { EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections })
                .Select(q => q.FullName)
                .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is PrintSystemException or InvalidOperationException)
        {
            return Array.Empty<string>();
        }
    }

    private void Print(object document, PrinterProfile profile, int copies)
    {
        using var server = new LocalPrintServer();
        using var queue = string.IsNullOrWhiteSpace(profile.PrinterName)
            ? LocalPrintServer.GetDefaultPrintQueue()
            : server.GetPrintQueue(profile.PrinterName);
        var ticket = queue.DefaultPrintTicket ?? new PrintTicket();
        ticket.CopyCount = Math.Clamp(copies, 1, PrintLimits.MaxCopies);
        var flow = _renderer.Render(document, profile);
        var writer = System.Printing.PrintQueue.CreateXpsDocumentWriter(queue);
        writer.Write(((IDocumentPaginatorSource)flow).DocumentPaginator, ticket);
    }
}
