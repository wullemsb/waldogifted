using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace WaldoGifted.Agents;

public static class WaldoTelemetry
{
    public const string SourceName = "WaldoGifted.Agents";

    public static readonly ActivitySource Activities = new(SourceName);
    public static readonly Meter Meter = new(SourceName);

    public static readonly Counter<long> RecommendationsCompleted =
        Meter.CreateCounter<long>("waldo.recommendations.completed");

    public static readonly Counter<long> RecommendationsFailed =
        Meter.CreateCounter<long>("waldo.recommendations.failed");

    public static readonly Counter<long> SpecialistFailures =
        Meter.CreateCounter<long>("waldo.specialist.failures");

    public static readonly Histogram<double> SpecialistDuration =
        Meter.CreateHistogram<double>("waldo.specialist.duration", unit: "ms");

    public static readonly Histogram<int> Severity =
        Meter.CreateHistogram<int>("waldo.mistake.severity");
}
