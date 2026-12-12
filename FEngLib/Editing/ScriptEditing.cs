using System;
using System.Linq;
using FEngLib.Objects;
using FEngLib.Packages;
using FEngLib.Scripts;
using FEngLib.Utils;

namespace FEngLib.Editing;

public static class ScriptEditing
{
    public static Script Duplicate(Package package, IObject<ObjectData> owner, Script original)
    {
        EnsureOwned(package, owner, original);
        var stem = new string((original.Name ?? "").ToUpperInvariant()
            .Where(character => character > 32 && character < 127 && character != '"').ToArray());
        if (stem.Length == 0) stem = "SCRIPT";

        string name;
        uint id;
        var suffix = "_COPY";
        var index = 2;
        do
        {
            name = stem[..Math.Min(stem.Length, 48 - suffix.Length)] + suffix;
            id = Hashing.BinHash(name);
            suffix = "_COPY_" + index++;
        } while (id == TwoPointAnimation.InitId || IdentityInUse(owner, name, id, except: null));

        var copy = (Script)original.Clone();
        copy.Name = name;
        copy.Id = id;
        if (copy.ChainedId == original.Id && ReferenceEquals(owner.FindScript(original.Id), original))
            copy.ChainedId = copy.Id;
        owner.AddScript(copy);
        return copy;
    }

    public static void Rename(Package package, IObject<ObjectData> owner, Script script, string name, uint id)
    {
        EnsureOwned(package, owner, script);
        if (script.Id == id && script.Name == name) return;
        if (script.Id == TwoPointAnimation.InitId || id == TwoPointAnimation.InitId)
            throw new ArgumentException("INIT is reserved for initialization.");
        if (IdentityInUse(owner, name, id, script))
            throw new ArgumentException("A script with this name or hash already exists on the object.");

        var oldId = script.Id;
        // References resolve to the first script with an ID in legacy files containing duplicates.
        if (id != oldId && ReferenceEquals(owner.FindScript(oldId), script))
        {
            foreach (var predecessor in owner.GetScripts().Where(candidate => candidate.ChainedId == oldId))
                predecessor.ChainedId = id;
            foreach (var (_, action) in AnimationTriggers.FindScriptResponses(package, owner, oldId))
            {
                if (action.IntParam.HasValue) action.IntParam = id;
                else if (name != null && Hashing.BinHash(name) == id) action.StringParam = name;
                else
                {
                    action.StringParam = null;
                    action.IntParam = id;
                }
            }
        }

        script.Name = name;
        script.Id = id;
    }

    private static bool IdentityInUse(IObject<ObjectData> owner, string name, uint id, Script except) =>
        owner.GetScripts().Any(script => !ReferenceEquals(script, except) && (script.Id == id ||
            name != null && string.Equals(script.Name, name, StringComparison.OrdinalIgnoreCase)));

    private static void EnsureOwned(Package package, IObject<ObjectData> owner, Script script)
    {
        if (owner == null || script == null || !package.Objects.Contains(owner) || !owner.GetScripts().Contains(script))
            throw new ArgumentException("The script does not belong to the selected object.");
    }
}
