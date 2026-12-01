param([switch]$ReplayWorkspaceLogs, [switch]$Installed)
$ErrorActionPreference = 'Stop'
$proj = (Get-Item -LiteralPath $PSScriptRoot).Parent.FullName
$root = (Get-Item -LiteralPath $proj).Parent.Parent.FullName
$dll = if ($Installed) { Join-Path $root 'BepInEx/plugins/DialogueFactFocus/DialogueFactFocus.dll' } else { Join-Path $proj 'bin/Release/netstandard2.1/DialogueFactFocus.dll' }
foreach ($dep in 'Silverpine_Data/Managed/UnityEngine.CoreModule.dll','Silverpine_Data/Managed/UnityEngine.dll','BepInEx/core/0Harmony.dll','BepInEx/core/BepInEx.dll','Silverpine_Data/Managed/Assembly-CSharp.dll') {
    $null = [Reflection.Assembly]::LoadFrom((Join-Path $root $dep))
}
$asm = [Reflection.Assembly]::LoadFrom($dll)
$focus = $asm.GetType('DialogueFactFocus.Plugin').GetMethod('Focus',[Reflection.BindingFlags]'NonPublic,Static')
$target = [NeuralNPC].GetMethod('GetDialogGenParams',[Reflection.BindingFlags]'NonPublic,Instance')
$n = 0
function Assert($ok, $description) { if (!$ok) { throw "Failed: $description" }; $script:n++ }
Assert ($target.ReturnType -eq [Threading.Tasks.Task[KoboldSharp.GenParams]] -and $target.GetParameters()[0].ParameterType -eq [bool]) 'Installed game hook signature'
Assert ('NovelAIEndpoint' -notin $asm.GetReferencedAssemblies().Name) 'Standalone DLL'
$marker = '(Relevant scene facts: '
$api = @('<api_system>', '<api_user>', '<api_assistant>')
$gemma = @("<|turn>system`n","<turn|>`n<|turn>user`n","<turn|>`n<|turn>model`n")
$qwen = @("<|im_start|>system`n","<|im_end|>`n<|im_start|>user`n","<|im_end|>`n<|im_start|>assistant`n")
$kayLore = "Name: Rue`nCharacter description: She runs the herb shop across the road from the bakery."
$room = 'He rents out rooms for 10 gold per night.'
$roomCard = "He owns a shed he sells for 150 gold. $room"
$orson = 'He lives in a secluded hunting cabin several hours north-west of Silverpine, works as a hunter, and travels to the tavern there once a week to supply game meat.'
$three = 'He lives north of the village. He travels every fortnight. He comes to deliver wool to the weaver.'
$ask = 'Where do you live, and how often and why do you come into town?'
function Scene($t,$card,$q,$lore='',$prefill='',$who='Rowan') {
    $t[0] + "Game setting.`n`nKnowledge Base:`n$lore`n`nBegin dialog." + $t[1] +
        "SYSTEM: Current time: noon.`nCurrent location: Herb Shop - Work Space: A small room.`nThis is the character description of Alex, the player's character:`nA traveler.`n`nThis is the character description of ${who}:`n$card`n`nWrite a single paragraph.`n`nAlex: Hello." +
        $t[2] + "${who}: How can I help?" + $t[1] + "Alex: $q" + $t[2] + $prefill
}
function Element($type,$content) { [NeuralNPC+DialogElement]::new([SpeakerType]$type,$content,42) }
function Apply($raw,$q,$t=$api,$history=@(),$after=@(),$limit=3,$who='Rowan') {
    # Avoid the Unity-dependent constructor; the production patch only needs the
    # assembled prompt and existing dialog list. Exercise the actual async adapter.
    $p = [Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject([KoboldSharp.GenParams])
    $p.prompt = $raw; $p.max_context_length=5120; $p.max_length=512
    $list = [Collections.Generic.List[NeuralNPC+DialogElement]]::new()
    foreach ($a in $history) { $list.Add($a) }
    $list.Add((Element Player $q))
    foreach ($a in $after) { $list.Add($a) }
    $p.dialogElementsWithInjected=$list; $before=@($list|ForEach-Object {$_.contents})
    $task=$focus.Invoke($null,@([Threading.Tasks.Task]::FromResult[KoboldSharp.GenParams]($p),$who,$t[1],$t[2],[int]$limit))
    $r=$task.GetAwaiter().GetResult()
    if (![object]::ReferenceEquals($p,$r) -or ![object]::ReferenceEquals($list,$r.dialogElementsWithInjected) -or
        ($before -join '|') -cne (($list|ForEach-Object {$_.contents}) -join '|') -or
        $r.max_length -ne 512 -or $r.max_context_length -ne 5120) {throw 'Game state or generation settings changed'}
    $r.prompt
}
function Cue($raw) { if (!$raw.Contains($marker)) { return '' }; $raw.Substring($raw.IndexOf($marker)).Split(' Use what answers')[0] }
foreach ($t in @($api,$gemma,$qwen)) {
    $pref = if ($t[0] -eq $api[0]) { '' } else { 'Rowan: *' }
    $raw = Scene $t $three $ask '' $pref
    $fixed = Apply $raw $ask $t
    $cue = Cue $fixed
    Assert ($cue -match 'north of the village.+every fortnight.+deliver wool' -and ($cue -split ' \| ').Count -eq 3) "Three intact facts ($($t[0]))"
    Assert ($fixed.EndsWith($t[2]+$pref) -and $fixed.Remove($fixed.LastIndexOf($t[2]) - ($fixed.Length-$raw.Length),$fixed.Length-$raw.Length) -ceq $raw) 'Only insertion before assistant boundary'
    Assert ((Apply $fixed $ask $t) -ceq $fixed) 'Retry is idempotent'
    Assert (((Cue (Apply $raw $ask $t -limit 2)) -split ' \| ').Count -eq 2) 'Two-fact setting'
}
$raw = Scene $api $orson $ask
$cue = Cue (Apply $raw $ask)
Assert ($cue.Contains($orson) -and !$cue.Contains(' | ')) 'Preserve one compound answer'
$direction='Trying to get there. Can you point it out from here?'
$hist=@((Element Player 'I need the bakery.'),(Element NPC 'Rowan: Are you trying to get to the bakery?'))
$raw=Scene $api 'He wears a hat.' $direction $kayLore
$multi=$raw.Replace("Alex: $direction", "Alex: $direction`n`nSYSTEM: (Rowan's turn.)")
$cue=Cue (Apply $multi $direction $api $hist @((Element System "(Rowan's turn.)")))
Assert ($cue.Contains('Current location: Herb Shop - Work Space.') -and $cue.Contains('Rue: She runs the herb shop across the road from the bakery.')) 'Group turn; location plus another profile, preserving owner'
$cue=Cue (Apply $raw $direction $api $hist -limit 1)
Assert ($cue.Contains('bakery') -and !$cue.Contains('Current location:')) 'One slot keeps the answer rather than the location'
Assert ((Apply $raw $direction $api $hist @((Element NPC 'Rowan: Already answered.'),(Element System "(Rowan's turn.)"))) -ceq $raw) 'No stale player request on later group NPC turn'
Assert ((Apply $raw $direction $api $hist @((Element System 'Something else happened.'))) -ceq $raw) 'No unsolicited system-event injection'
Assert ((Apply $raw $direction $api ($hist+@((Element NewDialogMarker '')))) -ceq $raw) 'No cross-scene history'
$price='Just for tonight. What do you charge per night?'
$raw=Scene $api $roomCard $price '' 'Rowan: *'
$hinted=Apply $raw $price $api @((Element NPC 'Rowan: Do you need a room?'))
$cue=Cue $hinted
Assert ($cue.Contains('10 gold') -and !$cue.Contains('150 gold') -and $hinted.EndsWith('<api_assistant>Rowan: *')) 'API prefill and correct room rate'
# Call the installed game's real API converter offline (no generation/network).
[NeuralNPC]::SYSTEM_TAG=$api[0]; [NeuralNPC]::USER_TAG=$api[1]; [NeuralNPC]::ASSISTANT_TAG=$api[2]
$convert = [APIModelHandler].GetMethod('ConvertRawPromptToApiDialogElements',[Reflection.BindingFlags]'NonPublic,Static')
$msgs=$convert.Invoke($null,@($hinted))
Assert ($msgs[-1].role.ToString() -eq 'assistant' -and $msgs[-1].content -ceq 'Rowan: *' -and $msgs[-2].role.ToString() -eq 'user' -and $msgs[-2].content.Contains($marker)) 'Game API conversion keeps cue in user message and prefill separate'
$emptyPrefill=$hinted.Substring(0,$hinted.Length-'Rowan: *'.Length)
$msgs=$convert.Invoke($null,@($emptyPrefill))
Assert ($msgs[-1].role.ToString() -eq 'user' -and $msgs[-1].content.Contains($marker)) 'Game API without prefill'
foreach ($q in @('Hello again.','Why are you angry?','*I wonder where you live.* Hello.','How often does Robin visit?','What do you charge for a saddle?','How much does a saddle cost?','Where is the smithy?')) {
    $raw=Scene $api $roomCard $q $kayLore
    Assert ((Apply $raw $q $api ($hist+@((Element NPC 'Rowan: Need a room?')))) -ceq $raw) "Abstain: $q"
}
$raw=Scene $api 'He sells a lamp for 3 gold. He sells a lamp for 4 gold.' 'What is the price of a lamp?'
Assert ((Apply $raw 'What is the price of a lamp?') -ceq $raw) 'Ambiguous price'
$raw=Scene $api 'He visits every week only if the pass is open.' 'How often do you visit?'
Assert ((Cue (Apply $raw 'How often do you visit?')).Contains('only if the pass is open.')) 'Preserve qualifier'
$raw=Scene $api 'He visits every week. He comes to deliver meat.' 'How often do you bake?'
Assert ((Apply $raw 'How often do you bake?') -ceq $raw) "Do not attach a visit schedule to an unrelated activity"
Assert ((Apply $raw 'Why are you angry here?') -ceq $raw) "An emotion question is not a reason for travel"
$raw=Scene $api 'He wears a hat.' 'Where is the inn?' 'Inn: A friendly tavern. It is opposite the mill.'
Assert ((Cue (Apply $raw 'Where is the inn?')).Contains('Inn: It is opposite the mill.')) 'World lore keeps its source subject past a sentence boundary'
$raw=Scene $api 'He wears a hat.' 'Where do you live?' "Name: Rue`nCharacter description: She lives in a palace."
Assert ((Apply $raw 'Where do you live?') -ceq $raw) "Do not borrow another NPC's home"
$raw=Scene $api $three $ask '' 'Unexpected speaker:'
Assert ((Apply $raw $ask) -ceq $raw) 'Unrecognized prefill'
Assert ((Apply 'Utility prompt without dialogue structure' $ask) -ceq 'Utility prompt without dialogue structure') 'Unsupported prompt layout'
$task=[Threading.Tasks.Task]::FromException[KoboldSharp.GenParams]([InvalidOperationException]::new('Original game failure'))
$failed=$focus.Invoke($null,@($task,'Rowan',$api[1],$api[2],3))
Assert ($failed.IsFaulted -and $failed.Exception.InnerException.Message -eq 'Original game failure') 'Original fault propagation'
if ($ReplayWorkspaceLogs) {
    # Substitute a staged question in memory. Only aggregate match counts are printed.
    $scenes=Get-Content -Raw -LiteralPath (Join-Path $root 'artifacts/Xialong-Turn-Cue-20261130/scenes.json')|ConvertFrom-Json
    foreach ($case in @(@('Kay','Where is the bakery from here?','bakery',2),@('Gareth','How much for a room per night?','10 gold',1),@('Orson',$ask,'game meat',1))) {
        $s=$scenes|Where-Object name -eq $case[0]
        $log=Get-Content -Raw -LiteralPath (Join-Path $root "BepInEx/LLMPromptLogs/$($s.file)")
        $blocks=[regex]::Matches($log,'(?ms)^=+ LLM REQUEST #\d+ =+.*?^-+ PROMPT BEGIN -+\r?\n(.*?)^-+ PROMPT END')
        $block=$blocks|Where-Object {$_.Groups[1].Value.Contains("This is the character description of $($s.name):")} | Select-Object -First 1
        $captured=$block.Groups[1].Value.TrimEnd()
        $replay=$captured + $api[1] + 'Tester: ' + $case[1] + $api[2]
        $cue=Cue (Apply $replay $case[1] $api -who $case[0])
        Assert ($cue.Contains($case[2]) -and ($cue -split ' \| ').Count -eq $case[3]) "Full game context: $($case[0])"
    }
    $novelDll=Join-Path $root 'BepInEx/plugins/NovelAIEndpoint.dll'
    if(Test-Path -LiteralPath $novelDll) {
        $na=[Reflection.Assembly]::LoadFrom($novelDll)
        $convert=$na.GetType('NovelAIEndpoint.NovelAIClient').GetMethod('ConvertMessages',[Reflection.BindingFlags]'NonPublic,Static')
        $msgs=$convert.Invoke($null,@($hinted))
        Assert ($msgs[-1].content -ceq 'Rowan: *' -and $msgs[-2].role -eq 'user' -and $msgs[-2].content.Contains($marker)) 'Optional installed NovelAI converter'
    }
}
"Passed $n checks against $([IO.Path]::GetFileName($dll))."
