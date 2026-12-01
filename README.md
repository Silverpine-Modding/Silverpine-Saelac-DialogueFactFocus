# Dialogue Fact Focus

Standalone BepInEx 5 plugin for Silverpine 1.7.3. When the player asks an NPC a factual question, the plugin copies up to three relevant **existing** facts near the end of the dialogue prompt. A hint is private prompt context, not a new line of conversation or a saved memory. Ordinary exchanges and ambiguous matches get no hint. No NovelAI dependency, API key, network call or reroll.

- Directions can pair a named landmark from world lore or another known character's profile with the current location. The relationship stays attached to its source: the bakery is across from the herb shop, not necessarily across from the player.
- A room-price question can promote the active NPC's nightly rate without also promoting the price of their shed.
- A multipart question can promote separate home, visit schedule and travel-purpose facts. If one source sentence contains all three, it is copied **once**, intact, including qualifications. This is a narrow English matcher, not a general search engine or a guarantee that a model will use the facts.

## Installation and settings

Put `DialogueFactFocus.dll` in `BepInEx/plugins/DialogueFactFocus/` and start Silverpine. BepInEx creates `BepInEx/config/com.silverpine.dialogue-fact-focus.cfg` on load:

| Setting | Default | Effect |
| --- | --- | --- |
| Enabled | true | Enable or disable fact hints. |
| Maximum facts | 3 | Cap of 1–3 distinct items; a location anchor also uses a slot. |

The BepInEx log should say `Dialogue Fact Focus 1.0.0 loaded (shared NPC dialogue prompt).` To remove it, close the game and remove this plugin's DLL. No changes to saves, the base game's assemblies, or any provider plugin are required.

## How it connects

A Harmony postfix wraps `NeuralNPC.GetDialogGenParams(bool)`. Both normal dialogue generation and its context-budget checks use this method. The plugin reads the current generating NPC and the typed conversation elements, then reads evidence from the lore and environment **already present in that request**. It does not read save files, query a global lore database, or treat an NPC's generated speech as evidence. Recent same-scene speech can help identify what “it” refers to. A group-chat turn marker is allowed after a player line; later NPC-to-NPC turns do not keep inheriting the old question.

The only mutation is a bounded insertion in the returned `GenParams.prompt`, immediately before the assistant tag for the active model. Dialogue elements, speaker prefills, role markers, generation settings and existing retries stay unchanged. This happens before Local GPU formatting or API dispatch (OpenRouter or an installed NovelAI endpoint). Rumors, expressions, utility requests, and other paths that do not build an NPC dialogue prompt are outside the patch. If the layout is unrecognized or the selector fails, the original prompt passes through.

## Verification

Build `DialogueFactFocus.csproj` with `dotnet build -c Release`. From PowerShell 7 run `./tests/Test-Focus.ps1`. It exercises the built DLL with Silverpine's actual request and dialogue types, the game's API message converter, and API, Gemma and Qwen role formats. In this development workspace, `-ReplayWorkspaceLogs` adds read-only checks against locally captured prompts for Kay, Gareth and Orson and optionally the installed NovelAI converter. `-Installed` tests the deployed DLL. No test generates a model reply.
