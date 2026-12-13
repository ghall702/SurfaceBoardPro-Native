namespace WhiteboardPro.Core.Ink;

/// <summary>2-D vector with the same arithmetic as perfect-freehand's vec.ts.</summary>
public readonly record struct Vec2(double X, double Y)
{
    public static Vec2 operator +(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec2 operator -(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec2 operator *(Vec2 a, double n) => new(a.X * n, a.Y * n);
    public static Vec2 operator -(Vec2 a) => new(-a.X, -a.Y);
}

/// <summary>A point given to <see cref="PerfectFreehand.GetStroke"/>; Pressure null means "not given".</summary>
public readonly record struct InputPoint(double X, double Y, double? Pressure = null);

public sealed class StrokePoint
{
    public Vec2 Point;
    public double Pressure;
    public Vec2 Vector;
    public double Distance;
    public double RunningLength;
}

public sealed record StrokeOptions
{
    public double Size { get; init; } = 16;
    public double Thinning { get; init; } = 0.5;
    public double Smoothing { get; init; } = 0.5;
    public double Streamline { get; init; } = 0.5;
    public bool SimulatePressure { get; init; } = true;
    public bool Last { get; init; }
    public bool CapStart { get; init; } = true;
    public bool CapEnd { get; init; } = true;
    /// <summary>0 = no taper (the website never tapers).</summary>
    public double TaperStart { get; init; }
    public double TaperEnd { get; init; }
}

/// <summary>
/// Faithful C# port of perfect-freehand 1.2.3 (MIT, Steve Ruiz), the exact version the website uses, so
/// strokes drawn here are the same shape as on pupils' iPads. Floating-point order is kept the same as the
/// JavaScript (including its loop accumulations and quirks) and checked against fixtures from the real package.
/// Only identity easing is supported (the website never sets easing).
/// </summary>
public static class PerfectFreehand
{
    private const double RateOfPressureChange = 0.275;
    private const double FixedPi = Math.PI + 0.0001;
    private const int StartCapSegments = 13;
    private const int EndCapSegments = 29;
    private const int CornerCapSegments = 13;
    private const double EndNoiseThreshold = 3;
    private const double MinStreamlineT = 0.15;
    private const double StreamlineTRange = 0.85;
    private const double MinRadius = 0.01;
    private const double DefaultFirstPressure = 0.25;
    private const double DefaultPressure = 0.5;
    private static readonly Vec2 UnitOffset = new(1, 1);

    public static List<Vec2> GetStroke(IReadOnlyList<InputPoint> points, StrokeOptions options) =>
        GetStrokeOutlinePoints(GetStrokePoints(points, options), options);

    // ---- vec.ts ----
    /// <summary>Math.hypot as V8 computes it for two arguments (scaled, Kahan-compensated sum).</summary>
    public static double Hypot(double a, double b)
    {
        a = Math.Abs(a); b = Math.Abs(b);
        if (double.IsInfinity(a) || double.IsInfinity(b)) return double.PositiveInfinity;
        if (double.IsNaN(a) || double.IsNaN(b)) return double.NaN;
        double max = Math.Max(a, b);
        if (max == 0) return 0;
        double sum = 0, compensation = 0;
        foreach (var v in new[] { a, b })
        {
            double n = v / max;
            double summand = n * n - compensation;
            double prelim = sum + summand;
            compensation = (prelim - sum) - summand;
            sum = prelim;
        }
        return Math.Sqrt(sum) * max;
    }

    private static Vec2 Per(Vec2 a) => new(a.Y, -a.X);
    private static double Dpr(Vec2 a, Vec2 b) => a.X * b.X + a.Y * b.Y;
    private static double Len(Vec2 a) => Hypot(a.X, a.Y);
    private static Vec2 Uni(Vec2 a) { var l = Len(a); return new(a.X / l, a.Y / l); }
    private static double Dist(Vec2 a, Vec2 b) => Hypot(a.Y - b.Y, a.X - b.X);
    private static double Dist2(Vec2 a, Vec2 b) { var dx = a.X - b.X; var dy = a.Y - b.Y; return dx * dx + dy * dy; }
    private static Vec2 Lrp(Vec2 a, Vec2 b, double t) => a + (b - a) * t;
    private static Vec2 LrpInto(Vec2 a, Vec2 b, double t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
    private static Vec2 Prj(Vec2 a, Vec2 b, double c) => a + b * c;

    private static Vec2 RotAround(Vec2 a, Vec2 c, double r)
    {
        double s = Math.Sin(r), co = Math.Cos(r);
        double px = a.X - c.X, py = a.Y - c.Y;
        double nx = px * co - py * s, ny = px * s + py * co;
        return new(nx + c.X, ny + c.Y);
    }

    private static bool IsValidPressure(double? p) => p is { } v && v >= 0;

    // ---- getStrokePoints.ts ----
    public static List<StrokePoint> GetStrokePoints(IReadOnlyList<InputPoint> points, StrokeOptions options)
    {
        double streamline = options.Streamline, size = options.Size;
        bool isComplete = options.Last;
        if (points.Count == 0) return [];

        double t = MinStreamlineT + (1 - streamline) * StreamlineTRange;
        var pts = points.ToList();

        if (pts.Count == 2)
        {
            var last = pts[1];
            pts.RemoveAt(1);
            var a = new Vec2(pts[0].X, pts[0].Y);
            for (int i = 1; i < 5; i++)
            {
                var p = Lrp(a, new Vec2(last.X, last.Y), i / 4.0);
                pts.Add(new InputPoint(p.X, p.Y)); // lrp drops pressure
            }
        }

        if (pts.Count == 1)
        {
            var p = new Vec2(pts[0].X, pts[0].Y) + UnitOffset;
            pts.Add(new InputPoint(p.X, p.Y, pts[0].Pressure));
        }

        var strokePoints = new List<StrokePoint>
        {
            new()
            {
                Point = new(pts[0].X, pts[0].Y),
                Pressure = IsValidPressure(pts[0].Pressure) ? pts[0].Pressure!.Value : DefaultFirstPressure,
                Vector = UnitOffset,
                Distance = 0,
                RunningLength = 0,
            },
        };

        bool hasReachedMinimumLength = false;
        double runningLength = 0;
        var prev = strokePoints[0];
        int max = pts.Count - 1;

        for (int i = 1; i < pts.Count; i++)
        {
            var point = isComplete && i == max
                ? new Vec2(pts[i].X, pts[i].Y)
                : Lrp(prev.Point, new Vec2(pts[i].X, pts[i].Y), t);

            if (prev.Point.X == point.X && prev.Point.Y == point.Y) continue;

            double distance = Dist(point, prev.Point);
            runningLength += distance;

            if (i < max && !hasReachedMinimumLength)
            {
                if (runningLength < size) continue;
                hasReachedMinimumLength = true;
            }

            prev = new StrokePoint
            {
                Point = point,
                Pressure = IsValidPressure(pts[i].Pressure) ? pts[i].Pressure!.Value : DefaultPressure,
                Vector = Uni(prev.Point - point),
                Distance = distance,
                RunningLength = runningLength,
            };
            strokePoints.Add(prev);
        }

        strokePoints[0].Vector = strokePoints.Count > 1 ? strokePoints[1].Vector : new Vec2(0, 0);
        return strokePoints;
    }

    // ---- simulatePressure.ts / getStrokeRadius.ts ----
    private static double SimulatePressure(double prevPressure, double distance, double size)
    {
        double sp = Math.Min(1, distance / size);
        double rp = Math.Min(1, 1 - sp);
        return Math.Min(1, prevPressure + (rp - prevPressure) * (sp * RateOfPressureChange));
    }

    private static double GetStrokeRadius(double size, double thinning, double pressure) => size * (0.5 - thinning * (0.5 - pressure));

    // ---- getStrokeOutlinePoints.ts ----
    private static List<Vec2> DrawDot(Vec2 center, double radius)
    {
        var offsetPoint = center + new Vec2(1, 1);
        var start = Prj(center, Uni(Per(center - offsetPoint)), -radius);
        var dot = new List<Vec2>();
        double step = 1.0 / StartCapSegments;
        for (double t = step; t <= 1; t += step) dot.Add(RotAround(start, center, FixedPi * 2 * t));
        return dot;
    }

    private static IEnumerable<Vec2> DrawRoundStartCap(Vec2 center, Vec2 rightPoint, int segments)
    {
        double step = 1.0 / segments;
        for (double t = step; t <= 1; t += step) yield return RotAround(rightPoint, center, FixedPi * t);
    }

    private static IEnumerable<Vec2> DrawFlatStartCap(Vec2 center, Vec2 leftPoint, Vec2 rightPoint)
    {
        var corners = leftPoint - rightPoint;
        var a = corners * 0.5;
        var b = corners * 0.51;
        return [center - a, center - b, center + b, center + a];
    }

    private static IEnumerable<Vec2> DrawRoundEndCap(Vec2 center, Vec2 direction, double radius, int segments)
    {
        var start = Prj(center, direction, radius);
        double step = 1.0 / segments;
        for (double t = step; t < 1; t += step) yield return RotAround(start, center, FixedPi * 3 * t);
    }

    private static IEnumerable<Vec2> DrawFlatEndCap(Vec2 center, Vec2 direction, double radius) =>
        [center + direction * radius, center + direction * (radius * 0.99), center - direction * (radius * 0.99), center - direction * radius];

    private static double ComputeInitialPressure(List<StrokePoint> points, bool simulate, double size)
    {
        double acc = points[0].Pressure;
        foreach (var curr in points.Take(10))
        {
            double pressure = curr.Pressure;
            if (simulate) pressure = SimulatePressure(acc, curr.Distance, size);
            acc = (acc + pressure) / 2;
        }
        return acc;
    }

    public static List<Vec2> GetStrokeOutlinePoints(List<StrokePoint> points, StrokeOptions options)
    {
        double size = options.Size, smoothing = options.Smoothing, thinning = options.Thinning;
        bool simulate = options.SimulatePressure, isComplete = options.Last;
        if (points.Count == 0 || size <= 0) return [];

        double totalLength = points[^1].RunningLength;
        double taperStart = options.TaperStart, taperEnd = options.TaperEnd;
        double minDistance = Math.Pow(size * smoothing, 2);

        var leftPts = new List<Vec2>();
        var rightPts = new List<Vec2>();

        double prevPressure = ComputeInitialPressure(points, simulate, size);
        double radius = GetStrokeRadius(size, thinning, points[^1].Pressure);
        double? firstRadius = null;
        var prevVector = points[0].Vector;
        var prevLeftPoint = points[0].Point;
        var prevRightPoint = prevLeftPoint;
        var tempLeftPoint = prevLeftPoint;
        var tempRightPoint = prevRightPoint;
        bool isPrevPointSharpCorner = false;

        for (int i = 0; i < points.Count; i++)
        {
            double pressure = points[i].Pressure;
            var (point, vector, distance, runningLength) = (points[i].Point, points[i].Vector, points[i].Distance, points[i].RunningLength);
            bool isLastPoint = i == points.Count - 1;

            if (!isLastPoint && totalLength - runningLength < EndNoiseThreshold) continue;

            if (thinning != 0)
            {
                if (simulate) pressure = SimulatePressure(prevPressure, distance, size);
                radius = GetStrokeRadius(size, thinning, pressure);
            }
            else
            {
                radius = size / 2;
            }

            firstRadius ??= radius;

            double taperStartStrength = runningLength < taperStart ? EaseOutQuad(runningLength / taperStart) : 1;
            double taperEndStrength = totalLength - runningLength < taperEnd ? EaseOutCubic((totalLength - runningLength) / taperEnd) : 1;
            radius = Math.Max(MinRadius, radius * Math.Min(taperStartStrength, taperEndStrength));

            var nextVector = (!isLastPoint ? points[i + 1] : points[i]).Vector;
            double nextDpr = !isLastPoint ? Dpr(vector, nextVector) : 1.0;
            double prevDpr = Dpr(vector, prevVector);

            bool isPointSharpCorner = prevDpr < 0 && !isPrevPointSharpCorner;
            bool isNextPointSharpCorner = nextDpr < 0;

            if (isPointSharpCorner || isNextPointSharpCorner)
            {
                var offset = Per(prevVector) * radius;
                double step = 1.0 / CornerCapSegments;
                for (double t = 0; t <= 1; t += step)
                {
                    tempLeftPoint = RotAround(point - offset, point, FixedPi * t);
                    leftPts.Add(tempLeftPoint);
                    tempRightPoint = RotAround(point + offset, point, FixedPi * -t);
                    rightPts.Add(tempRightPoint);
                }
                prevLeftPoint = tempLeftPoint;
                prevRightPoint = tempRightPoint;
                if (isNextPointSharpCorner) isPrevPointSharpCorner = true;
                continue; // (sic: prevPressure / prevVector are not updated here, as in the original)
            }

            isPrevPointSharpCorner = false;

            if (isLastPoint)
            {
                var offset = Per(vector) * radius;
                leftPts.Add(point - offset);
                rightPts.Add(point + offset);
                continue;
            }

            var off = Per(LrpInto(nextVector, vector, nextDpr)) * radius;

            tempLeftPoint = point - off;
            if (i <= 1 || Dist2(prevLeftPoint, tempLeftPoint) > minDistance)
            {
                leftPts.Add(tempLeftPoint);
                prevLeftPoint = tempLeftPoint;
            }

            tempRightPoint = point + off;
            if (i <= 1 || Dist2(prevRightPoint, tempRightPoint) > minDistance)
            {
                rightPts.Add(tempRightPoint);
                prevRightPoint = tempRightPoint;
            }

            prevPressure = pressure;
            prevVector = vector;
        }

        var firstPoint = points[0].Point;
        var lastPoint = points.Count > 1 ? points[^1].Point : points[0].Point + new Vec2(1, 1);
        var startCap = new List<Vec2>();
        var endCap = new List<Vec2>();

        if (points.Count == 1)
        {
            if (!(taperStart != 0 || taperEnd != 0) || isComplete)
                return DrawDot(firstPoint, firstRadius is { } fr && fr != 0 ? fr : radius);
        }
        else
        {
            if (taperStart != 0) { }
            else if (options.CapStart) startCap.AddRange(DrawRoundStartCap(firstPoint, rightPts[0], StartCapSegments));
            else startCap.AddRange(DrawFlatStartCap(firstPoint, leftPts[0], rightPts[0]));

            var direction = Per(-points[^1].Vector);
            if (taperEnd != 0) endCap.Add(lastPoint);
            else if (options.CapEnd) endCap.AddRange(DrawRoundEndCap(lastPoint, direction, radius, EndCapSegments));
            else endCap.AddRange(DrawFlatEndCap(lastPoint, direction, radius));
        }

        rightPts.Reverse();
        var result = new List<Vec2>(leftPts.Count + endCap.Count + rightPts.Count + startCap.Count);
        result.AddRange(leftPts);
        result.AddRange(endCap);
        result.AddRange(rightPts);
        result.AddRange(startCap);
        return result;
    }

    private static double EaseOutQuad(double t) => t * (2 - t);
    private static double EaseOutCubic(double t) { t -= 1; return t * t * t + 1; }
}
