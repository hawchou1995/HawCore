using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace HawCore;

public static class HawPatches
{
    // Applies only [HarmonyPatch] classes declared in anchor's namespace or its sub-namespaces.
    // The anchor must live in a non-empty namespace. Patch classes are processed in full-type-name
    // order and each failure is isolated and recorded so one broken class cannot block the rest.
    public static void PatchNamespace(Harmony harmony, Type anchor)
    {
        if (harmony == null)
        {
            throw new ArgumentNullException(nameof(harmony));
        }

        if (anchor == null)
        {
            throw new ArgumentNullException(nameof(anchor));
        }

        var rootNamespace = anchor.Namespace;
        if (string.IsNullOrWhiteSpace(rootNamespace))
        {
            throw new ArgumentException("Anchor type must be declared in a non-empty namespace.", nameof(anchor));
        }

        Type[] types;
        try
        {
            types = anchor.Assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            var loaded = new List<Type>();
            foreach (var candidate in ex.Types)
            {
                if (candidate != null)
                {
                    loaded.Add(candidate);
                }
            }

            HawSettings.ReportError($"[HawCore] patch scan could not load every type in {anchor.Assembly.GetName().Name}: {ex.Message}");
            if (loaded.Count == 0)
            {
                throw new InvalidOperationException($"[HawCore] patch scan found no loadable types in {anchor.Assembly.GetName().Name}.", ex);
            }
            types = loaded.ToArray();
        }
        catch (Exception ex)
        {
            var message = $"[HawCore] patch scan failed for {anchor.Assembly.GetName().Name}: {ex.GetType().Name}: {ex.Message}";
            HawSettings.ReportError(message);
            throw new InvalidOperationException(message, ex);
        }

        var patchTypes = new List<Type>();
        foreach (var type in types)
        {
            if (!InNamespace(type.Namespace, rootNamespace))
            {
                continue;
            }

            if (HasHarmonyPatchAttribute(type))
            {
                patchTypes.Add(type);
            }
        }

        if (patchTypes.Count == 0)
        {
            // A namespace without any [HarmonyPatch] class is a reasonable empty set, not a failure.
            return;
        }
        patchTypes.Sort((a, b) => string.CompareOrdinal(a.FullName, b.FullName));
        var applied = 0;
        var failed = 0;
        foreach (var type in patchTypes)
        {
            try
            {
                var patched = harmony.CreateClassProcessor(type).Patch();
                if (patched == null || patched.Count == 0)
                {
                    failed++;
                    HawSettings.ReportError($"[HawCore] Harmony patch class '{type.FullName}' applied no patches; check its [HarmonyPatch] target.");
                }
                else
                {
                    applied++;
                }
            }
            catch (Exception ex)
            {
                failed++;
                HawSettings.ReportError($"[HawCore] Harmony patch class '{type.FullName}' failed: {ex.GetType().Name}: {ex.Message}");
            }
        }

        if (applied == 0)
        {
            var message = $"[HawCore] no Harmony patches applied for namespace '{rootNamespace}': all {failed} candidate class(es) failed.";
            HawSettings.ReportError(message);
            throw new InvalidOperationException(message);
        }
    }

    private static bool InNamespace(string? candidate, string root)
    {
        if (string.IsNullOrEmpty(candidate))
        {
            return false;
        }

        return string.Equals(candidate, root, StringComparison.Ordinal) ||
               candidate!.StartsWith(root + ".", StringComparison.Ordinal);
    }

    private static bool HasHarmonyPatchAttribute(Type type)
    {
        foreach (var attribute in type.GetCustomAttributes(false))
        {
            if (attribute is HarmonyPatch)
            {
                return true;
            }
        }

        return false;
    }
}
