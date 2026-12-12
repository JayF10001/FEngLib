using System;
using System.Linq;
using System.Numerics;
using FEngLib.Objects;
using FEngLib.Scripts;
using FEngLib.Structures;
using FEngLib.Utils;

namespace FEngLib.Editing;

[Flags]
public enum AnimationChannels
{
    None = 0, Position = 1, Size = 2, Rotation = 4, Opacity = 8,
    All = Position | Size | Rotation | Opacity
}

public enum AnimationEasing { Linear, EaseIn, EaseOut, EaseInOut }

public readonly record struct AnimationMarker(Vector3 Position, Vector3 Size, float RotationZ, int Opacity);

public sealed record TwoPointAnimation(AnimationMarker Start, AnimationMarker End,
    int Duration, AnimationEasing Easing)
{
    public const int MaximumDuration = 600_000;
    public static uint InitId { get; } = Hashing.BinHash("INIT");

    public ScriptTracks CreateTracks(AnimationChannels channels, ObjectData reference, Script existing = null)
    {
        if (Duration is < 1 or > MaximumDuration) throw new ArgumentOutOfRangeException(nameof(Duration));
        if (!IsValid(Start) || !IsValid(End)) throw new ArgumentException("The animation markers are outside the supported range.");
        var original = existing?.GetTracks();
        if (channels.HasFlag(AnimationChannels.Opacity) && HasAnimatedRgb(original))
            throw new InvalidOperationException("The script has animated RGB. Its color track must be edited separately.");

        var tracks = new ScriptTracks();
        var rotationSweep = channels.HasFlag(AnimationChannels.Rotation) ? End.RotationZ - Start.RotationZ : 0;
        // Keep adjacent quaternion keys within the same hemisphere, including multi-turn rotations.
        var segments = Math.Min(Duration, Math.Max(Easing == AnimationEasing.Linear ? 1 : 12,
            (int)MathF.Ceiling(Math.Abs(rotationSweep) / 45f)));
        var fractions = new (int Time, float Value)[segments + 1];
        for (var i = 0; i <= segments; i++)
        {
            var time = (int)((long)Duration * i / segments);
            var progress = (float)time / Duration;
            var eased = Easing switch
            {
                AnimationEasing.EaseIn => progress * progress,
                AnimationEasing.EaseOut => progress * (2 - progress),
                AnimationEasing.EaseInOut => progress * progress * (3 - 2 * progress),
                _ => progress
            };
            fractions[i] = (time, eased);
        }

        void Fill<T>(Track<T> track, T origin, Func<float, T> offset) where T : struct
        {
            track.BaseKey = origin;
            track.Length = (uint)Duration;
            track.InterpType = TrackInterpolationMethod.Linear;
            // FNG stores offsets from the base. A key at 0 holds the start pose before interpolation.
            foreach (var (time, fraction) in fractions)
                track.DeltaKeys.AddLast(new TrackNode<T> { Time = time, Val = offset(fraction) });
        }

        if (channels.HasFlag(AnimationChannels.Position))
            Fill(tracks.Position = new Vector3Track(), Start.Position, t => (End.Position - Start.Position) * t);
        if (channels.HasFlag(AnimationChannels.Size))
            Fill(tracks.Size = new Vector3Track(), Start.Size, t => (End.Size - Start.Size) * t);
        if (channels.HasFlag(AnimationChannels.Opacity))
        {
            var color = original?.Color?.BaseKey ?? reference.Color;
            color.Alpha = Start.Opacity;
            Fill(tracks.Color = new ColorTrack(), color, t => new Color4(0, 0, 0,
                (int)MathF.Round((End.Opacity - Start.Opacity) * t)));
        }
        if (channels.HasFlag(AnimationChannels.Rotation))
        {
            var rotation = reference.Rotation;
            if (!float.IsFinite(rotation.LengthSquared()) || rotation.LengthSquared() < 0.000001f)
                rotation = Quaternion.Identity;
            rotation = Quaternion.Normalize(rotation);
            var referenceAngle = GetRotationZ(rotation);
            Fill(tracks.Rotation = new QuaternionTrack(), Quaternion.Identity, t => Quaternion.Normalize(
                rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitZ,
                    (Start.RotationZ + rotationSweep * t - referenceAngle) * MathF.PI / 180f)));
            for (var i = 1; i < fractions.Length; i++)
                if (Math.Abs(rotationSweep * (fractions[i].Value - fractions[i - 1].Value)) >= 179f)
                    throw new ArgumentException("Increase the duration or reduce the rotation between markers.");
        }

        ValidateDuration(Duration, existing, tracks);
        return tracks;
    }

    private static bool IsValid(AnimationMarker marker) =>
        Finite(marker.Position) && Finite(marker.Size) && marker.Opacity is >= 0 and <= 255 &&
        Math.Abs(marker.RotationZ) <= 3600f;

    private static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static void ValidateDuration(int duration, Script existing, ScriptTracks replacements)
    {
        if (existing == null || duration >= existing.Length) return;
        if (existing.Events.Any(item => item.Time > duration))
            throw new InvalidOperationException("The new duration would cut off an existing script event.");
        var untouched = FrontendChunkWriter.GetScriptTracks(existing.GetTracks());
        foreach (var (_, offset) in FrontendChunkWriter.GetScriptTracks(replacements))
            untouched.RemoveAll(item => item.offset == offset);
        if (untouched.Any(item => item.track.Length > duration || LastKeyTime(item.track) > duration))
            throw new InvalidOperationException("The new duration would cut off a track that is not being edited.");
    }

    private static int LastKeyTime(Track track) => track switch
    {
        Vector2Track t => t.DeltaKeys.Last?.Value.Time ?? 0,
        Vector3Track t => t.DeltaKeys.Last?.Value.Time ?? 0,
        QuaternionTrack t => t.DeltaKeys.Last?.Value.Time ?? 0,
        ColorTrack t => t.DeltaKeys.Last?.Value.Time ?? 0,
        _ => 0
    };

    public static bool HasAnimatedRgb(ScriptTracks tracks) => tracks?.Color?.DeltaKeys.Any(key =>
        key.Val.Red != 0 || key.Val.Green != 0 || key.Val.Blue != 0) == true;

    public static float GetRotationZ(Quaternion q) => MathF.Atan2(2 * (q.W * q.Z + q.X * q.Y),
        1 - 2 * (q.Y * q.Y + q.Z * q.Z)) * (180f / MathF.PI);

    public static void ReplaceTracks(ScriptTracks destination, ScriptTracks replacements)
    {
        if (replacements.Position != null) destination.Position = replacements.Position;
        if (replacements.Size != null) destination.Size = replacements.Size;
        if (replacements.Rotation != null) destination.Rotation = replacements.Rotation;
        if (replacements.Color != null) destination.Color = replacements.Color;
        if (replacements.Pivot != null) destination.Pivot = replacements.Pivot;
    }

    public static string NormalizeName(string name)
    {
        name = (name ?? "").Trim().ToUpperInvariant();
        if (name.Length is < 1 or > 48 || name.Any(c => c <= 32 || c >= 127 || c == '"'))
            throw new ArgumentException("Enter a name of 1 to 48 ASCII characters without spaces or double quotes.");
        return name;
    }

    public static Script Apply(IObject<ObjectData> target, Script existing, string name, int duration,
        ScriptTracks replacements)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(replacements);
        if (duration is < 1 or > MaximumDuration) throw new ArgumentOutOfRangeException(nameof(duration));
        if (existing != null && !target.GetScripts().Contains(existing))
            throw new ArgumentException("The script does not belong to the target object.", nameof(existing));
        ValidateDuration(duration, existing, replacements);
        if (existing == null)
        {
            name = NormalizeName(name);
            var id = Hashing.BinHash(name);
            if (target.GetScripts().Any(script => script.Id == id ||
                string.Equals(script.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("A script with this name or hash already exists on the object.");
            existing = target.CreateScript();
            existing.Name = name;
            existing.Id = id;
        }
        existing.Length = (uint)duration;
        ReplaceTracks(existing.GetTracks(), replacements);
        return existing;
    }
}
