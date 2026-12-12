using System;
using System.Collections.Generic;
using System.Linq;
using FEngLib.Messaging;
using FEngLib.Objects;
using FEngLib.Packages;
using FEngLib.Scripts;

namespace FEngLib.Editing;

public sealed record ScriptReferenceReport(IReadOnlyList<Script> Predecessors, IReadOnlyList<uint> EventIds,
    bool ScriptIdRemains = false)
{
    public bool HasReferences => Predecessors.Count > 0 || EventIds.Count > 0;
}

public static class ScriptDeletion
{
    public static ScriptReferenceReport Scan(Package package, IObject<ObjectData> owner, Script script) =>
        FindReferences(package, owner, script).Report;

    public static void Delete(Package package, IObject<ObjectData> owner, Script script, bool detachReferences = false)
    {
        var references = FindReferences(package, owner, script);
        if (references.Report.HasReferences && !detachReferences)
            throw new InvalidOperationException("The script still has incoming references.");
        if (!owner.RemoveScript(script))
            throw new InvalidOperationException("The script does not belong to the selected object.");

        if (references.Report.ScriptIdRemains) return;
        foreach (var previous in references.Report.Predecessors)
            previous.ChainedId = null;
        foreach (var (message, action) in references.Actions)
            message.Responses.Remove(action);
    }

    private static (ScriptReferenceReport Report, (MessageResponse Message, Response Action)[] Actions)
        FindReferences(Package package, IObject<ObjectData> owner, Script script)
    {
        if (owner == null || script == null || !package.Objects.Contains(owner) || !owner.GetScripts().Contains(script))
            throw new ArgumentException("The script does not belong to the selected object.");
        var remaining = owner.GetScripts().Where(candidate => !ReferenceEquals(candidate, script)).ToArray();
        var idRemains = remaining.Any(candidate => candidate.Id == script.Id);
        // A legacy duplicate after the first match is never the target of a reference.
        if (idRemains && !ReferenceEquals(owner.FindScript(script.Id), script))
            return (new ScriptReferenceReport(Array.Empty<Script>(), Array.Empty<uint>()),
                Array.Empty<(MessageResponse, Response)>());
        var predecessors = remaining.Where(candidate => candidate.ChainedId == script.Id).ToArray();

        var actions = AnimationTriggers.FindScriptResponses(package, owner, script.Id).ToArray();
        return (new ScriptReferenceReport(predecessors, actions.Select(entry => entry.Message.Id).Distinct().ToArray(), idRemains), actions);
    }
}
