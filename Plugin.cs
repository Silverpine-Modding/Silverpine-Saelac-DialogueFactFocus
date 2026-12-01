using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using KoboldSharp;

namespace DialogueFactFocus;

[BepInPlugin(Id, "Dialogue Fact Focus", "1.0.0")]
public sealed class Plugin : BaseUnityPlugin
{
    internal const string Id = "com.silverpine.dialogue-fact-focus";
    private static ConfigEntry<bool> enabledEntry;
    private static ConfigEntry<int> maxFacts;
    private static BepInEx.Logging.ManualLogSource log;
    private static int warned;
    private Harmony harmony;

    private void Awake()
    {
        log = Logger;
        enabledEntry = Config.Bind("Dialogue", "Enabled", true, "Bring relevant existing game facts forward in NPC replies to the player.");
        maxFacts = Config.Bind("Dialogue", "Maximum facts", 3, new ConfigDescription(
            "Maximum distinct facts per reply. A compound source sentence counts once.",
            new AcceptableValueRange<int>(1, 3)));
        harmony = new Harmony(Id);
        harmony.PatchAll(typeof(Plugin).Assembly);
        Logger.LogInfo("Dialogue Fact Focus 1.0.0 loaded (shared NPC dialogue prompt).");
    }

    private void OnDestroy() => harmony?.UnpatchSelf();

    private static void WarnOnce(Exception ex)
    {
        if (Interlocked.Exchange(ref warned, 1) == 0)
            log?.LogWarning("Skipped fact focus; using Silverpine's unmodified prompt. " + ex.GetType().Name);
    }

    [HarmonyPatch(typeof(NeuralNPC), "GetDialogGenParams", typeof(bool))]
    private static class DialoguePatch
    {
        private static void Postfix(NeuralNPC __instance, ref Task<GenParams> __result)
        {
            if (!enabledEntry.Value) return;
            try
            {
                __result = Focus(__result, __instance.GetFinalName(), NeuralNPC.USER_TAG, NeuralNPC.ASSISTANT_TAG, maxFacts.Value);
            }
            catch (Exception ex) { WarnOnce(ex); }
        }
    }

    internal static async Task<GenParams> Focus(Task<GenParams> original, string active, string userTag, string assistantTag, int limit)
    {
        // Let a fault or cancellation from the game propagate as before.
        GenParams p = await original;
        try
        {
            var turns = p?.dialogElementsWithInjected;
            if (turns == null || string.IsNullOrWhiteSpace(active)) return p;
            int last = turns.Count - 1;
            // Group chat can append exactly this synthetic turn marker. Never use a
            // stale player question to coach a later NPC-to-NPC or system turn.
            if (last >= 0 && turns[last].speakerType == SpeakerType.System &&
                turns[last].contents == "(" + active + "'s turn.)") last--;
            if (last < 0 || turns[last].speakerType != SpeakerType.Player) return p;
            var question = FactFocus.Spoken(turns[last].contents);
            var intents = FactFocus.Intents(question);
            if (intents.Count == 0) return p;
            var history = new List<string>();
            for (int i = last - 1; i >= 0 && i >= last - 3; i--)
            {
                var t = turns[i];
                if (t.speakerType == SpeakerType.NewDialogMarker || t.speakerType == SpeakerType.System) break;
                if (t.speakerType == SpeakerType.Player) history.Add(FactFocus.Spoken(t.contents));
                else if (t.speakerType == SpeakerType.NPC && t.contents.StartsWith(active + ": ", StringComparison.Ordinal))
                    history.Add(FactFocus.Spoken(t.contents.Substring(active.Length + 2)));
            }
            p.prompt = FactFocus.Apply(p.prompt, active, userTag, assistantTag, question, string.Join(" ", history), intents, limit);
        }
        catch (Exception ex) { WarnOnce(ex); }
        return p;
    }
}
