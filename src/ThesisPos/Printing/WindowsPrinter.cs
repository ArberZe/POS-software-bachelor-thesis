using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ThesisPos.Domain;
using ThesisPos.Infrastructure;
using ThesisPos.Fiscal;
using Microsoft.EntityFrameworkCore;

namespace ThesisPos.Printing;

public interface IReceiptPrinter { string Print(Receipt receipt, string printerName, bool copy, bool offline); }
public sealed class WindowsPrinter : IReceiptPrinter
{
    public string Print(Receipt receipt, string printerName, bool copy, bool offline)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (string.IsNullOrWhiteSpace(printerName)) throw new RuleException("Select an installed ESC/POS 80 mm printer in Settings.");
        var bytes = Raster(receipt, copy, offline);
        if (!OpenPrinter(printerName, out var handle, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var info = new DocInfo { DocumentName = "ThesisPOS " + receipt.VerificationNo, DataType = "RAW" };
            var job = StartDocPrinter(handle, 1, info); if (job == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                if (!StartPagePrinter(handle)) throw new Win32Exception(Marshal.GetLastWin32Error());
                if (!WritePrinter(handle, bytes, bytes.Length, out var written) || written != bytes.Length) throw new IOException("Incomplete printer write; paper output may be partial.");
                if (!EndPagePrinter(handle)) throw new IOException("Printer page completion unconfirmed.");
            }
            finally { if (!EndDocPrinter(handle)) throw new IOException("Printer job completion unconfirmed."); }
            return "Spooler job " + job + "; output assumed successful unless reported otherwise.";
        }
        finally { ClosePrinter(handle); }
    }
    [SupportedOSPlatform("windows")]
    public static byte[] Raster(Receipt r, bool copy, bool offline)
    {
        const int width = 576;
        using var bitmap = RenderBitmap(r, copy, offline);
        using var output = new MemoryStream(); output.Write([0x1b, 0x40]);
        // Raster chunks avoid firmware limits on tall receipts. Text is rasterized for Albanian/English accents.
        for (var top = 0; top < bitmap.Height; top += 256)
        {
            var height = Math.Min(256, bitmap.Height - top); var rowBytes = width / 8;
            output.Write([0x1d, 0x76, 0x30, 0, (byte)rowBytes, 0, (byte)(height & 255), (byte)(height >> 8)]);
            for (var y = top; y < top + height; y++) for (var x = 0; x < width; x += 8)
            { byte b = 0; for (var bit = 0; bit < 8; bit++) if (bitmap.GetPixel(x + bit, y).GetBrightness() < .5f) b |= (byte)(0x80 >> bit); output.WriteByte(b); }
        }
        output.Write([0x0a, 0x0a, 0x0a, 0x1d, 0x56, 0]); return output.ToArray();
    }
    [SupportedOSPlatform("windows")]
    public static Bitmap RenderBitmap(Receipt r, bool copy, bool offline)
    {
        const int width = 576, margin = 16, contentWidth = width - margin * 2, gutter = 16;
        var rows = ReceiptRenderer.Layout(Json.Read<ReceiptSnapshot>(r.Snapshot), copy, offline);
        using var normal = new Font("Consolas", 22, FontStyle.Regular, GraphicsUnit.Pixel);
        using var small = new Font("Consolas", 18, FontStyle.Regular, GraphicsUnit.Pixel);
        using var header = new Font("Consolas", 24, FontStyle.Bold, GraphicsUnit.Pixel);
        using var notice = new Font("Consolas", 18, FontStyle.Bold, GraphicsUnit.Pixel);
        using var total = new Font("Consolas", 30, FontStyle.Bold, GraphicsUnit.Pixel);
        Font RowFont(ReceiptRow row) => row.Style switch { "header" => header, "notice" => notice, "total" => total, "small" => small, _ => normal };
        using var leftFormat = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.None };
        using var rightFormat = new StringFormat(leftFormat) { Alignment = StringAlignment.Far };
        using var centerFormat = new StringFormat(leftFormat) { Alignment = StringAlignment.Center };
        using var measure = new Bitmap(width, 1);
        using var mg = Graphics.FromImage(measure);
        mg.TextRenderingHint = TextRenderingHint.SingleBitPerPixelGridFit;
        var dimensions = rows.Select(row =>
        {
            if (row.Style == "space") return (Height: 20, RightWidth: 0);
            var font = RowFont(row);
            var rightWidth = row.Right == null ? 0 : Math.Min(294, (int)Math.Ceiling(mg.MeasureString(row.Right, font, int.MaxValue, rightFormat).Width) + 4);
            var leftWidth = rightWidth == 0 ? contentWidth : contentWidth - rightWidth - gutter;
            var height = mg.MeasureString(row.Left, font, leftWidth, leftFormat).Height;
            if (row.Right != null) height = Math.Max(height, mg.MeasureString(row.Right, font, rightWidth, rightFormat).Height);
            return (Height: (int)Math.Ceiling(height) + (row.Style == "total" ? 16 : 3), RightWidth: rightWidth);
        }).ToArray();
        using var ms = new MemoryStream(ReceiptRenderer.QrPng(r, 4));
        using var qr = new Bitmap(ms);
        if (qr.Width > contentWidth) throw new RuleException("QR exceeds tested print-head width.");
        var bitmap = new Bitmap(width, dimensions.Sum(x => x.Height) + qr.Height + 64);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.White);
        g.TextRenderingHint = TextRenderingHint.SingleBitPerPixelGridFit;
        var y = 12;
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i]; var (height, rightWidth) = dimensions[i];
            if (row.Style != "space")
            {
                var font = RowFont(row);
                var leftWidth = rightWidth == 0 ? contentWidth : contentWidth - rightWidth - gutter;
                var format = row.Style is "header" or "center" or "notice" ? centerFormat : leftFormat;
                var top = y + (row.Style == "total" ? 8 : 0);
                g.DrawString(row.Left, font, Brushes.Black, new RectangleF(margin, top, leftWidth, height), format);
                if (row.Right != null)
                    g.DrawString(row.Right, font, Brushes.Black, new RectangleF(width - margin - rightWidth, top, rightWidth, height), rightFormat);
            }
            y += height;
        }
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.DrawImageUnscaled(qr, (width - qr.Width) / 2, y + 16);
        return bitmap;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private sealed class DocInfo { [MarshalAs(UnmanagedType.LPWStr)] public string DocumentName = ""; [MarshalAs(UnmanagedType.LPWStr)] public string? OutputFile; [MarshalAs(UnmanagedType.LPWStr)] public string DataType = "RAW"; }
    [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool OpenPrinter(string name, out IntPtr printer, IntPtr defaults);
    [DllImport("winspool.drv", SetLastError = true)] private static extern bool ClosePrinter(IntPtr printer);
    [DllImport("winspool.drv", EntryPoint = "StartDocPrinterW", SetLastError = true, CharSet = CharSet.Unicode)] private static extern int StartDocPrinter(IntPtr printer, int level, [In] DocInfo info);
    [DllImport("winspool.drv", SetLastError = true)] private static extern bool EndDocPrinter(IntPtr printer);
    [DllImport("winspool.drv", SetLastError = true)] private static extern bool StartPagePrinter(IntPtr printer);
    [DllImport("winspool.drv", SetLastError = true)] private static extern bool EndPagePrinter(IntPtr printer);
    [DllImport("winspool.drv", SetLastError = true)] private static extern bool WritePrinter(IntPtr printer, byte[] bytes, int count, out int written);
}
public sealed class PrintService(Administration admin, DeliveryQueue queue, IReceiptPrinter printer, ReceiptRenderer renderer)
{
    public Task<bool> ReportFailure(long id, string actor) => admin.Write(actor, "PaperOutputReportedFailed", new { id }, async db =>
    {
        var job = await db.Deliveries.FindAsync(id) ?? throw new RuleException("Receipt missing.");
        if (job.PrintAttempts == 0 || job.PrintState is not ("AssumedPrinted" or "SpooledUnconfirmed" or "OperatorConfirmed" or "Uncertain" or "OperatorReportedFailure"))
            throw new RuleException("No completed paper-print attempt to report.");
        job.PrintState = "OperatorReportedFailure";
        return true;
    });

    public async Task<string> Output(long id, bool copy, bool paper, bool consent, string actor)
    {
        await queue.AttemptBeforePrint(id);
        var output = await admin.Write(actor, paper ? "PrintRequested" : "ElectronicDeliveryRequested", new { id, copy, consent }, async db =>
        {
            var r = await db.Receipts.FindAsync(id) ?? throw new RuleException("Receipt missing."); var job = await db.Deliveries.FindAsync(id) ?? throw new InvalidOperationException(); var s = Json.Read<ReceiptSnapshot>(r.Snapshot);
            if (job.State is "Rejected" or "Sending") throw new RuleException("Printing is unavailable until the rejected/in-flight submission is resolved.");
            if (!copy && job.PrintAttempts > 0) throw new RuleException("An original was already attempted. Print a marked copy.");
            if (copy && job.PrintAttempts == 0) throw new RuleException("Create the original before a copy.");
            if (!paper && (s.Payments.Any(x => x.Method == "Cash") || !consent)) throw new RuleException("Electronic delivery requires a non-cash payment and recorded buyer consent.");
            job.OriginalOffline ??= s.Offline || job.State is not ("Accepted" or "Simulated");
            job.PrintAttempts++; job.PrintState = paper ? "Printing" : "ElectronicPrepared";
            return (r, offline: job.OriginalOffline.Value, printerName: (await db.Merchant())?.PrinterName ?? "");
        });
        if (!paper) return renderer.Html(output.r, copy, output.offline);
        try
        {
            var result = printer.Print(output.r, output.printerName, copy, output.offline);
            await admin.Write(actor, "PrintSpooled", new { id, result }, async db => { (await db.Deliveries.FindAsync(id))!.PrintState = "AssumedPrinted"; return true; }); return result;
        }
        catch
        {
            await admin.Write(actor, "PrintUncertain", new { id }, async db => { (await db.Deliveries.FindAsync(id))!.PrintState = "Uncertain"; return true; }); throw;
        }
    }
}
