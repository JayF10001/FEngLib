using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using FEngLib;
using FEngLib.Editing;
using FEngLib.Objects;
using FEngLib.Packages;
using FEngLib.Scripts;
using FEngLib.Structures;
using FEngRender.Data;
using FEngRender.Scripts;

namespace FEngTestBench;

internal static class AnimationEditingTests
{
    internal static int Run(string directory)
    {
        var checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidDataException(message);
            checks++;
        }

        void Reject<T>(Action action, string message) where T : Exception
        {
            try { action(); }
            catch (T) { checks++; return; }
            throw new InvalidDataException(message);
        }

        var package = new Package { Name = "Animation.fng", Filename = "animation" };
        var image = FrontendObjectFactory.Create(package, ObjectType.Image, "IMAGE");
        image.Data.Color = new Color4(12, 34, 56, 255);
        var init = image.FindScript(TwoPointAnimation.InitId);
        var uv = new Vector2Track { BaseKey = new Vector2(0.25f, 0.25f) };
        ((ImageScriptTracks)init.GetTracks()).UpperLeft = uv;
        init.Events.Add(new Event { Time = 500, EventId = 123, Target = 456 });
        init.ChainedId = 0x456;
        init.Flags = 2;
        init.Length = 600;

        var start = new AnimationMarker(image.Data.Position, image.Data.Size, 0, 255);
        var end = new AnimationMarker(start.Position + new Vector3(100, 80, 0), start.Size * 2, 360, 0);
        var spec = new TwoPointAnimation(start, end, 600, AnimationEasing.EaseIn);
        var tree = RenderTree.Create(package);
        var node = RenderTree.GetAllTreeNodesForRendering(tree).OfType<RenderTreeImage>().Single();
        var replacements = spec.CreateTracks(AnimationChannels.All, image.Data);
        var history = new PackageEditHistory(package);
        var draft = (ScriptTracks)init.GetTracks().Clone();
        TwoPointAnimation.ReplaceTracks(draft, replacements);
        RenderGeometry.Prepare(tree, previewFrames: new Dictionary<IObject<ObjectData>, ScriptPreviewFrame>
        {
            [image] = new(init.Id, 300) { DraftTracks = draft }
        });
        Check(Vector3.Distance(node.EvaluatedData.Position, start.Position + new Vector3(25, 20, 0)) < 0.001f,
            "Eased draft position did not reach one-quarter of the distance at its midpoint.");
        Check(node.UpperLeft == uv.BaseKey && image.GetScripts().Count() == 1 && init.GetTracks().Position == null && !history.IsDirty,
            "Draft preview lost a UV track or modified the package.");

        var script = TwoPointAnimation.Apply(image, null, "intro", spec.Duration, replacements);
        Check(history.Commit("Create animation script") && image.GetScripts().Count() == 2 && script.Name == "INTRO",
            "The named script was not attached and recorded once.");
        Check(history.Undo() && image.FindScript(script.Id) == null && history.Redo() && ReferenceEquals(image.FindScript(script.Id), script),
            "Undo/redo did not restore the complete script.");
        Check(TrackInterpolation.Interpolate(script.GetTracks().Position, 0) == start.Position &&
            TrackInterpolation.Interpolate(script.GetTracks().Size, 600) == end.Size &&
            TrackInterpolation.Interpolate(script.GetTracks().Color, 600).Alpha == end.Opacity,
            "Marker values did not reach both endpoints.");
        Check(Math.Abs(TwoPointAnimation.GetRotationZ(TrackInterpolation.Interpolate(script.GetTracks().Rotation, 300)) - 90) < 0.01f,
            "The rotation skipped the intended turn at the midpoint.");
        Reject<ArgumentException>(() => TwoPointAnimation.Apply(image, null, "Intro", 600, replacements),
            "A duplicate script was accepted.");

        var initChange = spec.CreateTracks(AnimationChannels.Position, image.Data, init);
        TwoPointAnimation.Apply(image, init, null, 600, initChange);
        Check(ReferenceEquals(((ImageScriptTracks)init.GetTracks()).UpperLeft, uv) && init.Events.Count == 1 &&
            init.ChainedId == 0x456 && init.Flags == 2, "Editing INIT discarded unrelated tracks or script metadata.");
        Reject<InvalidOperationException>(() => (spec with { Duration = 200 }).CreateTracks(AnimationChannels.Position, image.Data, init),
            "A shorter duration silently truncated an event.");

        var path = Path.Combine(directory, "animation-editing.feng");
        using (var file = File.Create(path))
        using (var writer = new BinaryWriter(file))
            new FrontendChunkWriter(package).Write(writer);
        using var reader = new BinaryReader(new MemoryStream(File.ReadAllBytes(path)[8..]));
        var reloaded = new FrontendPackageLoader(new HashResolver()).Load(reader).Objects.Single();
        var saved = reloaded.FindScript(script.Id);
        var savedInit = reloaded.FindScript(TwoPointAnimation.InitId);
        Check(saved.Length == 600 && saved.GetTracks().Position.DeltaKeys.Last.Value.Time == 600 &&
            TrackInterpolation.Interpolate(saved.GetTracks().Position, 600) == end.Position &&
            TrackInterpolation.Interpolate(saved.GetTracks().Color, 600).Red == image.Data.Color.Red &&
            Quaternion.Dot(TrackInterpolation.Interpolate(saved.GetTracks().Rotation, 300),
                TrackInterpolation.Interpolate(script.GetTracks().Rotation, 300)) > 0.9999f,
            "The saved script did not retain its sampled tracks.");
        Check(savedInit.Events.Single().Time == 500 && savedInit.ChainedId == 0x456 &&
            ((ImageScriptTracks)savedInit.GetTracks()).UpperLeft.BaseKey == uv.BaseKey,
            "The saved INIT lost its event, chain or UV track.");
        Console.WriteLine($"Animation editing tests passed: {checks}");
        return checks;
    }
}
