using TrackNet.Data;

namespace TrackNet.Gps;

public readonly record struct TrackFix(DateTime Time, decimal Latitude, decimal Longitude, int SpeedKmh)
{
    public double MetersTo(TrackFix other) =>
        GpsTrackGap.DistanceMeters(Latitude, Longitude, other.Latitude, other.Longitude);
}

public enum FixDecision { Accept, Jump, Impossible, Recovering, Resume, Unordered }

public sealed record AntiSpoofLimits(int MaxSpeedKmh = 220, int MinJumpMeters = 100,
    int RecoveryPoints = 5, int ReturnRadiusMeters = 100, int SpeedToleranceKmh = 80);

// One instance per vehicle. Feed in GPS time order, never in server arrival order.
public sealed class GpsAntiSpoof
{
    private readonly AntiSpoofLimits limits;
    private TrackFix? valid, received;
    private int good;
    public bool Active { get; private set; }
    internal DateTime? LastTime => received?.Time;
    internal DateTime? AnchorTime => valid?.Time;
    internal GpsAntiSpoof Snapshot() => (GpsAntiSpoof)MemberwiseClone();

    // After a cold start we know when the last rejection occurred, but never
    // persist its coordinates. Require fresh confirmation before resuming.
    internal void Seed(TrackFix anchor, bool active)
    {
        valid = received = anchor;
        Active = active;
        good = 0;
    }

    public GpsAntiSpoof(AntiSpoofLimits? settings = null)
    {
        limits = settings ?? new();
        if (limits.MaxSpeedKmh <= 0 || limits.MinJumpMeters < 0 || limits.ReturnRadiusMeters < 0 ||
            limits.RecoveryPoints < 1 || limits.SpeedToleranceKmh < 0)
            throw new ArgumentOutOfRangeException(nameof(settings));
    }

    private bool Impossible(TrackFix from, TrackFix to, out double speed)
    {
        var distance = from.MetersTo(to);
        speed = distance * 3.6 / (to.Time - from.Time).TotalSeconds;
        return distance >= limits.MinJumpMeters && speed > limits.MaxSpeedKmh;
    }

    public FixDecision Evaluate(TrackFix point)
    {
        if (received is not { } previous || valid is not { } anchor)
        {
            received = valid = point;
            return FixDecision.Accept;
        }
        if (point.Time <= previous.Time) return FixDecision.Unordered;
        received = point;
        var badStep = Impossible(previous, point, out var speed);
        if (!Active)
        {
            if (badStep)
            {
                Active = true;
                good = 0;
                return FixDecision.Jump;
            }
            valid = point;
            return FixDecision.Accept;
        }

        // A jump back to the known location may itself be implausibly fast.
        // Count it as the first candidate, never as a confirmed recovery by itself.
        var near = anchor.MetersTo(point) <= limits.ReturnRadiusMeters;
        if (!near && (badStep || Impossible(anchor, point, out _)))
        {
            good = 0;
            return FixDecision.Impossible;
        }
        if (badStep || Math.Abs(speed - point.SpeedKmh) > limits.SpeedToleranceKmh)
        {
            good = near ? 1 : 0;
            return FixDecision.Recovering;
        }
        if (++good < limits.RecoveryPoints) return FixDecision.Recovering;
        valid = point;
        Active = false;
        return FixDecision.Resume; // Start a new segment, no incoming mileage.
    }
}
