using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using FEngLib;
using FEngLib.Editing;
using FEngLib.Messaging;
using FEngLib.Objects;
using FEngLib.Packages;
using FEngLib.Scripts;
using FEngLib.Utils;

namespace FEngTestBench;

internal static class AnimationTriggerTests
{
    public static int Run(string directory)
    {
        var checks = 0;
        void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidDataException(message);
            checks++;
        }

        void Reject<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { checks++; return; }
            throw new InvalidDataException($"Expected {typeof(T).Name}.");
        }

        var package = new Package { Name = "Trigger.fng", Filename = "trigger" };
        var firstTarget = FrontendObjectFactory.Create(package, ObjectType.Group, "ORIGINAL_TARGET");
        var target = FrontendObjectFactory.Create(package, ObjectType.Image, "ANIMATED_TARGET");
        var start = TwoPointAnimation.Apply(target, null, "FE_INIT_TEST_UNREFERENCED", 5000, new ScriptTracks());
        var follow = TwoPointAnimation.Apply(target, null, "RETURN_TO_POSITION", 200, new ScriptTracks());
        var right = Hashing.BinHash("RIGHT");
        var pad = Hashing.BinHash("PAD_RIGHT");
        var direct = Hashing.BinHash("EXISTING_DIRECT_EVENT");
        var route = new MessageTargets { MsgId = right };
        route.Targets.Add(firstTarget.Guid);
        package.MessageTargetLists.Add(route);
        var forward = new Response { Id = 1, IntParam = right };
        package.MessageResponses.Add(new MessageResponse { Id = pad, Responses = { forward } });
        package.MessageDefinitions.Add(new Package.MessageDefinition { Name = "RIGHT", Category = "Input" });
        var sound = new Response { Id = 3, IntParam = Hashing.BinHash("SOUND_RIGHT") };
        target.MessageResponses.Add(new MessageResponse { Id = direct, Responses = { sound } });
        var history = new PackageEditHistory(package);
        Check(AnimationTriggers.AvailableEvents(package, target).ToHashSet().SetEquals(new[] { right, direct }),
            "Only existing broadcasts and direct messages should be available for binding.");

        var events = new HashSet<uint> { right, direct };
        AnimationTriggers.Apply(package, target, start, events, follow.Id);
        Check(start.ChainedId == follow.Id && route.Targets.SequenceEqual(new[] { firstTarget.Guid, target.Guid }) &&
              AnimationTriggers.BoundEvents(target, start.Id).SetEquals(events) && ReferenceEquals(package.MessageResponses[0].Responses[0], forward),
            "Adding a binding failed to preserve the original event routing.");
        Check(ReferenceEquals(target.MessageResponses.Single(item => item.Id == direct).Responses[0], sound) &&
            package.MessageTargetLists.Count == 1, "Adding a direct response changed its sound or invented a broadcast route.");
        Check(history.Commit("Bind"), "Bindings and the chain were not recorded.");
        AnimationTriggers.Apply(package, target, start, events, follow.Id);
        Check(!history.Commit("Duplicate"), "Applying the same trigger duplicated a route or response.");
        Check(history.Undo() && start.ChainedId == null && route.Targets.SequenceEqual(new[] { firstTarget.Guid }) &&
            AnimationTriggers.BoundEvents(target, start.Id).Count == 0, "One undo did not restore the previous graph.");
        Check(history.Redo() && start.ChainedId == follow.Id && AnimationTriggers.BoundEvents(target, start.Id).SetEquals(events),
            "Redo did not restore both the triggers and next script.");

        Reject<InvalidOperationException>(() => AnimationTriggers.Apply(package, target, follow, new HashSet<uint> { right }, null));
        Reject<ArgumentException>(() => AnimationTriggers.Apply(package, target, start, events, start.Id));
        Reject<ArgumentException>(() => AnimationTriggers.Apply(package, target, start, new HashSet<uint> { pad }, follow.Id));
        Check(start.ChainedId == follow.Id && AnimationTriggers.BoundEvents(target, start.Id).SetEquals(events),
            "Failed preflight changed the package.");

        var path = Path.Combine(directory, "animation-trigger.feng");
        using (var writer = new BinaryWriter(File.Create(path))) new FrontendChunkWriter(package).Write(writer);
        using var reader = new BinaryReader(new MemoryStream(File.ReadAllBytes(path)[8..]));
        var reopened = new FrontendPackageLoader(new HashResolver()).Load(reader);
        var saved = reopened.Objects.Single(item => item.Guid == target.Guid);
        var savedStart = saved.FindScript(start.Id);
        Check(start.Id > int.MaxValue && savedStart.ChainedId == follow.Id && AnimationTriggers.BoundEvents(saved, savedStart.Id).SetEquals(events) &&
            reopened.MessageTargetLists.Single().Targets.SequenceEqual(route.Targets), "The trigger hash, route or chain did not roundtrip.");
        Check(reopened.MessageDefinitions.Single().Name == "RIGHT" && reopened.MessageDefinitions.Single().Category == "Input",
            "Saving a binding dropped the existing name of the event.");

        AnimationTriggers.Apply(package, target, follow, new HashSet<uint> { direct }, null, replaceExisting: true);
        Check(!AnimationTriggers.BoundEvents(target, start.Id).Contains(direct) &&
            AnimationTriggers.BoundEvents(target, follow.Id).Contains(direct) && target.MessageResponses[0].Responses[0] == sound,
            "Explicit rebinding changed an unrelated action.");
        AnimationTriggers.Apply(package, target, start, new HashSet<uint>(), null);
        Check(start.ChainedId == null && AnimationTriggers.AvailableEvents(package, target).Contains(right) &&
            AnimationTriggers.BoundEvents(target, start.Id).Count == 0, "Unbinding should keep the original event available.");

        AnimationTriggers.Apply(package, target, start, new HashSet<uint> { right }, follow.Id);
        var newId = Hashing.BinHash("RENAMED");
        ScriptEditing.Rename(package, target, follow, "RENAMED", newId);
        Check(start.ChainedId == newId && AnimationTriggers.BoundEvents(target, newId).SetEquals(new[] { direct }),
            "Renaming a script did not update its trigger and incoming chain.");
        CheckDeletion(directory, Check, action => Reject<InvalidOperationException>(action));
        CheckCopyRename(directory, Check, action => Reject<ArgumentException>(action));
        Console.WriteLine($"Animation trigger tests passed: {checks}");
        return checks;
    }

    private static void CheckCopyRename(string directory, Action<bool, string> check, Action<Action> reject)
    {
        var package = new Package { Name = "CopyRename.fng", Filename = "copy-rename" };
        var owner = FrontendObjectFactory.Create(package, ObjectType.MultiImage, "OWNER");
        var other = FrontendObjectFactory.Create(package, ObjectType.Image, "OTHER");
        Script Create(IObject<ObjectData> obj, string name) => TwoPointAnimation.Apply(obj, null, name, 600, new ScriptTracks());
        var begin = Create(owner, "BEGIN");
        var animation = Create(owner, "MOTION");
        var finish = Create(owner, "FINISH");
        var otherMotion = Create(other, "MOTION");
        var originalId = animation.Id;
        var renameId = Hashing.BinHash("MOTION_RENAMED");
        begin.ChainedId = originalId;
        animation.ChainedId = finish.Id;
        animation.Flags = 2;
        animation.Events.Add(new Event { EventId = Hashing.BinHash("TIMED"), Time = 200, Target = other.Guid });
        var tracks = (MultiImageScriptTracks)animation.GetTracks();
        tracks.Position = new Vector3Track { Length = 600, BaseKey = new Vector3(10, 15, 20) };
        tracks.Position.DeltaKeys.AddLast(new TrackNode<Vector3> { Time = 600, Val = Vector3.One });
        tracks.BottomRight3 = new Vector2Track { Length = 600, BaseKey = Vector2.One };
        var local = new Response { Id = 0, IntParam = originalId };
        var foreign = new Response { Id = 0x300, IntParam = originalId, Target = owner.Guid };
        var named = new Response { Id = 0x301, StringParam = animation.Name, Target = owner.Guid };
        var otherLocal = new Response { Id = 0, IntParam = otherMotion.Id };
        var unrelated = new Response { Id = 1, IntParam = originalId, Target = owner.Guid };
        var right = Hashing.BinHash("RIGHT");
        owner.MessageResponses.Add(new MessageResponse { Id = right, Responses = { local, unrelated } });
        other.MessageResponses.Add(new MessageResponse { Id = Hashing.BinHash("FOREIGN"), Responses = { foreign, otherLocal } });
        package.MessageResponses.Add(new MessageResponse { Id = Hashing.BinHash("PACKAGE"), Responses = { named } });
        var history = new PackageEditHistory(package);

        var copy = ScriptEditing.Duplicate(package, owner, animation);
        var copyTracks = (MultiImageScriptTracks)copy.GetTracks();
        check(copy.Name == "MOTION_COPY" && copy.Id != originalId && copy.Length == animation.Length &&
            copy.Flags == animation.Flags && copy.ChainedId == finish.Id &&
            copy.Events.Single().EventId == animation.Events.Single().EventId &&
            copyTracks.BottomRight3.BaseKey == tracks.BottomRight3.BaseKey &&
            AnimationTriggers.BoundEvents(owner, copy.Id).Count == 0 && begin.ChainedId == originalId,
            "Copy did not preserve script data, or it unexpectedly took over a trigger.");
        copyTracks.Position.DeltaKeys.Last.Value.Val = Vector3.Zero;
        copyTracks.BottomRight3.BaseKey = Vector2.Zero;
        copy.Events.Single().Time = 350;
        check(tracks.Position.DeltaKeys.Last.Value.Val == Vector3.One && tracks.BottomRight3.BaseKey == Vector2.One &&
            animation.Events.Single().Time == 200, "A copied script shares mutable data with its original.");
        check(history.Commit("Duplicate") && history.Undo() && !history.CanUndo &&
            owner.FindScript(copy.Id) == null && owner.FindScript(originalId) == animation &&
            history.Redo() && owner.FindScript(copy.Id) == copy, "Copy must undo and redo as one action.");

        reject(() => ScriptEditing.Rename(package, owner, animation, copy.Name, copy.Id));
        reject(() => ScriptEditing.Rename(package, owner, animation, "INIT", TwoPointAnimation.InitId));
        check(!history.Commit("Rejected rename"), "A rejected rename changed the graph.");
        ScriptEditing.Rename(package, owner, animation, "MOTION_RENAMED", renameId);
        check(begin.ChainedId == renameId && local.IntParam == renameId && foreign.IntParam == renameId &&
            named.StringParam == animation.Name && otherLocal.IntParam == originalId && unrelated.IntParam == originalId &&
            copy.Id != renameId && copy.ChainedId == finish.Id,
            "Rename missed a reference or changed references belonging to another script.");
        check(history.Commit("Rename") && history.Undo() && begin.ChainedId == originalId &&
            local.IntParam == originalId && foreign.IntParam == originalId && named.StringParam == "MOTION" &&
            animation.Name == "MOTION" && animation.Id == originalId && owner.FindScript(copy.Id) == copy,
            "Rename must undo its name, ID, triggers and chain together.");
        check(history.Redo() && begin.ChainedId == renameId && foreign.IntParam == renameId &&
            named.StringParam == "MOTION_RENAMED", "Redo must restore the renamed script and its references.");

        var path = Path.Combine(directory, "copy-rename-animation.feng");
        using (var writer = new BinaryWriter(File.Create(path))) new FrontendChunkWriter(package).Write(writer);
        using var reader = new BinaryReader(new MemoryStream(File.ReadAllBytes(path)[8..]));
        var reopened = new FrontendPackageLoader(new HashResolver()).Load(reader);
        var saved = reopened.Objects.Single(obj => obj.Guid == owner.Guid);
        check(saved.FindScript(begin.Id).ChainedId == renameId && saved.FindScript(renameId)?.Name == "MOTION_RENAMED" &&
            AnimationTriggers.BoundEvents(saved, renameId).Contains(right) &&
            ((MultiImageScriptTracks)saved.FindScript(copy.Id).GetTracks()).BottomRight3.BaseKey == Vector2.Zero &&
            ((MultiImageScriptTracks)saved.FindScript(renameId).GetTracks()).BottomRight3.BaseKey == Vector2.One &&
            reopened.MessageResponses.Single().Responses.Single().StringParam == "MOTION_RENAMED",
            "Saving and reopening lost the copied track or renamed references.");
    }

    private static void CheckDeletion(string directory, Action<bool, string> check, Action<Action> reject)
    {
        var package = new Package { Name = "DeleteScript.fng", Filename = "delete-script" };
        var owner = FrontendObjectFactory.Create(package, ObjectType.Image, "OWNER");
        var other = FrontendObjectFactory.Create(package, ObjectType.Image, "OTHER");
        Script Create(IObject<ObjectData> obj, string name) => TwoPointAnimation.Apply(obj, null, name, 200, new ScriptTracks());
        var first = Create(owner, "FIRST");
        var middle = Create(owner, "MIDDLE");
        var last = Create(owner, "LAST");
        var otherMiddle = Create(other, "MIDDLE");
        first.ChainedId = middle.Id;
        middle.ChainedId = last.Id;
        var localId = Hashing.BinHash("LOCAL");
        var externalId = Hashing.BinHash("EXTERNAL");
        var packageId = Hashing.BinHash("PACKAGE");
        var localPlay = new Response { Id = 0, IntParam = middle.Id };
        var otherAction = new Response { Id = 3, IntParam = middle.Id };
        var explicitPlay = new Response { Id = 0x300, Target = owner.Guid, IntParam = middle.Id };
        var namedResponse = new Response { Id = 0x301, Target = owner.Guid, StringParam = middle.Name };
        var otherPlay = new Response { Id = 0, IntParam = otherMiddle.Id };
        var message = new MessageResponse { Id = localId, Responses = { localPlay, otherAction } };
        var external = new MessageResponse { Id = externalId, Responses = { explicitPlay, namedResponse, otherPlay } };
        var packageResponse = new MessageResponse { Id = packageId, Responses = { new Response
            { Id = 0, Target = owner.Guid, IntParam = middle.Id } } };
        owner.MessageResponses.Add(message);
        other.MessageResponses.Add(external);
        package.MessageResponses.Add(packageResponse);
        var route = new MessageTargets { MsgId = localId, Targets = { owner.Guid, other.Guid } };
        package.MessageTargetLists.Add(route);
        var history = new PackageEditHistory(package);

        var report = ScriptDeletion.Scan(package, owner, middle);
        check(report.Predecessors.SequenceEqual(new[] { first }) &&
            report.EventIds.ToHashSet().SetEquals(new[] { localId, externalId, packageId }), "The deletion report must identify all scoped references.");
        reject(() => ScriptDeletion.Delete(package, owner, middle));
        check(!history.Commit("Declined"), "An unconfirmed deletion changed the graph.");

        ScriptDeletion.Delete(package, owner, middle, detachReferences: true);
        check(first.ChainedId == null && owner.FindScript(middle.Id) == null && owner.FindScript(last.Id) == last,
            "Deleting the middle script must clear only the incoming chain and keep the follow-up.");
        check(message.Responses.SequenceEqual(new[] { otherAction }) && external.Responses.SequenceEqual(new[] { otherPlay }) &&
            packageResponse.Responses.Count == 0 && route.Targets.SequenceEqual(new[] { owner.Guid, other.Guid }),
            "Deleting references changed an unrelated action or event route.");
        check(history.Commit("Delete script") && history.Undo() && !history.CanUndo &&
            owner.FindScript(middle.Id) == middle && first.ChainedId == middle.Id && middle.ChainedId == last.Id &&
            message.Responses.SequenceEqual(new[] { localPlay, otherAction }) &&
            external.Responses.SequenceEqual(new[] { explicitPlay, namedResponse, otherPlay }) && packageResponse.Responses.Count == 1,
            "One undo must restore the script, chain and all original event responses in order.");
        check(history.Redo() && owner.FindScript(middle.Id) == null && first.ChainedId == null && packageResponse.Responses.Count == 0,
            "One redo must remove the same script and references.");

        var path = Path.Combine(directory, "deleted-animation-script.feng");
        using (var writer = new BinaryWriter(File.Create(path))) new FrontendChunkWriter(package).Write(writer);
        using var reader = new BinaryReader(new MemoryStream(File.ReadAllBytes(path)[8..]));
        var reopened = new FrontendPackageLoader(new HashResolver()).Load(reader);
        var savedOwner = reopened.Objects.Single(obj => obj.Guid == owner.Guid);
        check(savedOwner.FindScript(middle.Id) == null && savedOwner.FindScript(first.Id).ChainedId == null &&
            savedOwner.FindScript(last.Id) != null && savedOwner.MessageResponses.Single().Responses.Single().Id == otherAction.Id &&
            reopened.MessageResponses.Single().Responses.Count == 0,
            "Saving and reopening recreated a deleted script or reference.");

        check(history.Undo(), "The roundtrip check must leave the in-memory test unchanged.");
        var duplicate = owner.CreateScript();
        duplicate.Id = middle.Id;
        check(!ScriptDeletion.Scan(package, owner, duplicate).HasReferences &&
            ScriptDeletion.Scan(package, owner, middle) is { HasReferences: true, ScriptIdRemains: true },
            "The active script of a duplicate ID must show its replacement to the user.");
        ScriptDeletion.Delete(package, owner, middle, detachReferences: true);
        check(owner.FindScript(middle.Id) == duplicate && first.ChainedId == middle.Id && message.Responses.Contains(localPlay),
            "Deleting the first duplicate removed references to the surviving script ID.");
    }
}
