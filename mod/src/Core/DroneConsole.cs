// PZA's NarkOS: the 'drone' program, game-free. Author: PZA. Licence: GPLv3 or later.
// Commands for the loitering drone of PZA's Stobe's Foundry (the user, 2026-12-13): launch, feed, mode, fire, recall, status. The drone, its
// missiles and its full-screen feed are Foundry's; this only asks. 'drone feed' shows the drone's view on this terminal's CRT when the
// Foundry gives its pose, else it opens Foundry's full-screen feed.
using System.Globalization;
using System.Numerics;

namespace PZA.NarkOS.Core;

public interface IDrone
{
    bool Present { get; }
    /// <summary>Whether the pose is readable, so the view can be shown inside the CRT.</summary>
    bool HasPose { get; }
    /// <summary>The first drone in the air (or the feed's): where its camera is, the spot it looks at, one line of readouts.</summary>
    bool Pose(out Vector3 eye, out Vector3 mark, out string readout);
    string Launch(float x, float z);
    string Fire(string mode);
    string Recall();
    string Feed(bool on);
    string Mode(string mode);
    string Status();
}

/// <summary>The drone's camera as the game camera takes it (pivot on the ground, yaw, pitch down, distance).</summary>
public readonly record struct DroneCamera(Vector2 Pivot, float Yaw, float Pitch, float Distance, float TargetY)
{
    /// <summary>From the eye and the spot it looks at; zoom moves the camera along that line. Null when either is not a number.</summary>
    public static DroneCamera? From(Vector3 eye, Vector3 mark, float zoom)
    {
        var d = mark - eye;
        float length = d.Length();
        if (!float.IsFinite(length) || length < 1f || !float.IsFinite(zoom)) return null;
        float flat = MathF.Sqrt(d.X * d.X + d.Z * d.Z);
        return new DroneCamera(new Vector2(mark.X, mark.Z), MathF.Atan2(-d.X, -d.Z), Math.Clamp(MathF.Atan2(-d.Y, flat), 0.05f, 1.5f),
            Math.Max(20f, length / Math.Clamp(zoom, 1f, 4f)), mark.Y);
    }
}

public sealed class DroneConsole(IDrone drone, Func<IReadOnlyList<TopoBeacon>> places, Func<Vector2?> view)
{
    public Action<string>? Log;

    public IEnumerable<Line> Run(IReadOnlyList<string> args)
    {
        if (!drone.Present)
            return [new("drone: no drone on this network.", Ink.Inverse), new("(PZA's Stobe's Foundry 0.17.14 or newer provides one.)", Ink.Dim)];
        if (args.Count == 0)
            return [.. Said(drone.Status()), .. Help()];
        string verb = args[0].ToLowerInvariant();
        if (verb != "status") Log?.Invoke("drone: typed '" + string.Join(' ', args) + "'");
        var rest = args.Skip(1).ToArray();
        return verb switch
        {
            "status" => Said(drone.Status()),
            "launch" => Launch(rest),
            "feed" => Feed(rest),
            "mode" => rest.Length == 1 ? Said(drone.Mode(rest[0].ToLowerInvariant())) : [new("drone: mode laser | lock | steer", Ink.Inverse)],
            "fire" => Said(drone.Fire(rest.Length > 0 ? rest[0].ToLowerInvariant() : "")),
            "recall" => Said(drone.Recall()),
            _ => Help(),
        };
    }

    static IEnumerable<Line> Help() =>
    [
        new("DRONE: loitering drone control", Ink.Bright),
        new(" drone launch [X, Z|town]  circle there (or where you look)", Ink.Normal),
        new(" drone feed                its view, on this screen", Ink.Normal),
        new(" drone feed full | off     Foundry's full-screen feed", Ink.Normal),
        new(" drone mode laser|lock|steer", Ink.Normal),
        new(" drone fire [mode]         one guided missile", Ink.Normal),
        new(" drone recall | status", Ink.Normal),
    ];

    static IEnumerable<Line> Said(string answer) =>
        (answer ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(12).Select(l => new Line("drone: " + l, Ink.Normal)).ToArray();

    IEnumerable<Line> Launch(string[] rest)
    {
        if (rest.Length == 0)
            return view() is { } at ? Said(drone.Launch(at.X, at.Y)) : [new("drone: launch X, Z  |  launch <town>", Ink.Inverse)];
        string text = string.Join(' ', rest);
        if (LaunchControl.Coordinates(text, out float x, out float z)) return Said(drone.Launch(x, z));
        var named = places().Where(p => p.Name.Length > 0 && p.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).ToArray();
        var exact = named.Where(p => p.Name.Equals(text, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (exact.Length > 0) named = exact;
        if (named.Length != 1) return [new(named.Length == 0 ? "drone: no place by that name." : $"drone: {named.Length} places match; give more of the name.", Ink.Inverse)];
        return [new("drone: to " + named[0].Name, Ink.Bright), .. Said(drone.Launch(named[0].WorldXz.X, named[0].WorldXz.Y))];
    }

    IEnumerable<Line> Feed(string[] rest)
    {
        string how = rest.Length > 0 ? rest[0].ToLowerInvariant() : "";
        if (how == "off") return Said(drone.Feed(false));
        if (how == "full") return Said(drone.Feed(true));
        if (how.Length > 0) return Help();
        // here only when no CRT session started: no pose from this Foundry, or nothing in the air
        if (drone.HasPose) return [new("drone: no drone in the air ('drone launch').", Ink.Dim)];
        return [new("drone: this Foundry gives no view for the CRT; full screen instead.", Ink.Dim), .. Said(drone.Feed(true))];
    }
}
