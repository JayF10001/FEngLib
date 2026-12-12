using System;
using System.Collections.Generic;
using System.Linq;
using FEngLib.Messaging;
using FEngLib.Objects;
using FEngLib.Packages;
using FEngLib.Scripts;
using FEngLib.Utils;

namespace FEngLib.Editing;

/// <summary>Edits local script-start responses to messages already used by the interface.</summary>
public static class AnimationTriggers
{
    private const uint PlayScriptAction = 0;

    public static IEnumerable<uint> AvailableEvents(Package package, IObject<ObjectData> obj) =>
        package.MessageTargetLists.Select(list => list.MsgId).Concat(obj.MessageResponses.Select(response => response.Id)).Distinct();

    public static IReadOnlySet<uint> BoundEvents(IObject<ObjectData> obj, uint scriptId) => obj.MessageResponses
        .Where(response => response.Responses.Any(action => IsPlayScript(action) && action.IntParam == scriptId))
        .Select(response => response.Id).ToHashSet();

    public static IEnumerable<uint> CompetingScripts(IObject<ObjectData> obj, uint eventId, uint scriptId)
    {
        var group = obj.MessageResponses.FirstOrDefault(item => item.Id == eventId);
        if (group == null) return Array.Empty<uint>();
        var scripts = group.Responses.Where(IsPlayScript).Select(action => action.IntParam.Value).ToArray();
        return scripts.Contains(scriptId) ? Array.Empty<uint>() : scripts.Distinct();
    }

    private static bool IsPlayScript(Response action) =>
        action.Id == PlayScriptAction && action.Target == 0 && action.IntParam.HasValue;

    internal static IEnumerable<(MessageResponse Message, Response Action)> FindScriptResponses(
        Package package, IObject<ObjectData> owner, uint scriptId) =>
        package.Objects.SelectMany(obj => obj.MessageResponses
                .Select(message => (Message: message, Local: ReferenceEquals(obj, owner))))
            .Concat(package.MessageResponses.Select(message => (Message: message, Local: false)))
            .SelectMany(entry => entry.Message.Responses
                .Where(action => ReferencesScript(action, entry.Local, owner.Guid, scriptId))
                .Select(action => (entry.Message, Action: action)));

    private static bool ReferencesScript(Response action, bool local, uint ownerGuid, uint scriptId)
    {
        // The stock loader and mouse responses also use 0x300 and 0x301 with script IDs.
        if (action.Id is not (PlayScriptAction or 0x300 or 0x301) ||
            !(action.Target == 0 ? local : action.Target == ownerGuid)) return false;
        if (action.IntParam.HasValue) return action.IntParam.Value == scriptId;
        return action.StringParam is { Length: > 0 } name && Hashing.BinHash(name) == scriptId;
    }

    public static void Apply(Package package, IObject<ObjectData> obj, Script script,
        IReadOnlySet<uint> events, uint? nextScript, bool replaceExisting = false)
    {
        if (!package.Objects.Contains(obj) || !obj.GetScripts().Contains(script))
            throw new ArgumentException("The script does not belong to the selected object.");
        if (nextScript != script.ChainedId && nextScript.HasValue &&
            (nextScript.Value == script.Id || obj.FindScript(nextScript.Value) == null))
            throw new ArgumentException("Choose another existing script on this object as the next script.");
        var available = AvailableEvents(package, obj).ToHashSet();
        if (!available.IsSupersetOf(events)) throw new ArgumentException("One of the selected interface events no longer exists.");
        if (!replaceExisting && events.Any(eventId => CompetingScripts(obj, eventId, script.Id).Any()))
            throw new InvalidOperationException("The selected event already starts a different script on this object.");

        var bound = BoundEvents(obj, script.Id);
        foreach (var group in obj.MessageResponses.Where(group => bound.Contains(group.Id) && !events.Contains(group.Id)))
            group.Responses.RemoveAll(action => IsPlayScript(action) && action.IntParam == script.Id);

        foreach (var id in events.Except(bound).OrderBy(id => id))
        {
            var routes = package.MessageTargetLists.Where(list => list.MsgId == id).ToArray();
            if (routes.Length > 0 && !routes.Any(list => list.Targets.Contains(obj.Guid)))
                routes[0].Targets.Add(obj.Guid);

            var group = obj.MessageResponses.FirstOrDefault(item => item.Id == id);
            if (group == null)
            {
                group = new MessageResponse { Id = id };
                obj.MessageResponses.Add(group);
            }

            var insertion = group.Responses.FindIndex(IsPlayScript);
            if (insertion >= 0) group.Responses.RemoveAll(IsPlayScript);
            else insertion = group.Responses.Count;
            group.Responses.Insert(insertion, new Response { Id = PlayScriptAction, IntParam = script.Id });
        }

        // Keep subscriptions and empty direct handlers available for rebinding after a save/reopen.
        script.ChainedId = nextScript;
    }
}
