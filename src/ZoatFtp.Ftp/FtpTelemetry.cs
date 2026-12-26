using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace ZoatFtp.Ftp;

/// <summary>The <c>ZoatFtp</c> activity source and meter. They flow to OpenTelemetry and Azure Monitor without extra code.</summary>
internal static class FtpTelemetry
{
    public const string Name = "ZoatFtp";

    public static readonly ActivitySource ActivitySource = new(Name);

    private static readonly Meter Meter = new(Name);

    public static readonly Counter<long> BytesSent = Meter.CreateCounter<long>("zoatftp.bytes.sent", "By", "Bytes sent to servers");

    public static readonly Counter<long> BytesReceived = Meter.CreateCounter<long>("zoatftp.bytes.received", "By", "Bytes received from servers");

    public static readonly Histogram<double> OperationDuration = Meter.CreateHistogram<double>("zoatftp.operation.duration", "s", "Duration of client operations");

    public static readonly UpDownCounter<long> ActiveConnections = Meter.CreateUpDownCounter<long>("zoatftp.connections.active", "{connection}", "Open connections");
}
