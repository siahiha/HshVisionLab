# Run after building HshVisionLab with --artifacts-path .codex-build/verify.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
$workspace = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$verificationBin = Join-Path $workspace '.codex-build/verify/bin/HshVisionLab/debug'
$resolver = [ResolveEventHandler] { param($sender, $eventArgs)
    $file = Join-Path $verificationBin (([Reflection.AssemblyName]::new($eventArgs.Name)).Name + '.dll')
    if (Test-Path -LiteralPath $file) { return [Reflection.Assembly]::LoadFrom($file) }
    return $null
}
[AppDomain]::CurrentDomain.add_AssemblyResolve($resolver)
try {
    Add-Type -Path (Join-Path $verificationBin 'HshDetectionEngin.Abstractions.dll')
    $assembly = [Reflection.Assembly]::LoadFrom((Join-Path $verificationBin 'HshVisionLab.dll'))
    $formType = $assembly.GetType('HshVisionLab.CameraSettingsForm', $true)
    $configureFace = $formType.GetMethod('ConfigureFaceModelNames', [Reflection.BindingFlags]'Static,NonPublic')
    $languageProperty = $assembly.GetType('HshVisionLab.UiLocalization', $true).GetProperty('Current', [Reflection.BindingFlags]'Static,Public')
    $faceNames = Get-Content (Join-Path $workspace 'HshDetectionEngin.Abstractions/Models/face-model-names.json') -Raw | ConvertFrom-Json -AsHashtable
    foreach ($persian in @($true, $false)) {
        $languageProperty.SetValue($null, [Enum]::Parse($languageProperty.PropertyType, $(if ($persian) { 'Persian' } else { 'English' })))
        foreach ($recognition in @($false, $true)) {
            $faceCombo = [Windows.Forms.ComboBox]::new()
            try {
                $faceCombo.DropDownStyle = [Windows.Forms.ComboBoxStyle]::DropDownList
                [void]$configureFace.Invoke($null, @($faceCombo, $recognition))
                foreach ($stem in $faceNames.Keys) {
                    $file = $stem + '.onnx'
                    [void]$faceCombo.Items.Add($file)
                    $faceCombo.SelectedItem = $file
                    $label = if ($persian) { $faceNames[$stem].fa } else { $faceNames[$stem].en }
                    if ($faceCombo.SelectedItem -cne $file -or $faceCombo.GetItemText($file) -cne $label) { throw 'Face combo label or original selection value changed unexpectedly.' }
                    if ([HshDetectionEngin.FaceModelDisplayNames]::Get(('C:\private\' + $file.ToUpperInvariant()), $persian, $recognition) -cne $label) { throw 'Face aliases must accept paths, extensions and case variants.' }
                }
            } finally { $faceCombo.Dispose() }
        }
    }
    if ([HshDetectionEngin.FaceModelDisplayNames]::Get('C:\private\custom_int8.onnx', $true, $true) -cne 'مدل شناسایی چهره کم‌حجم') { throw 'Custom face model exposed an internal name.' }
    Write-Output 'PASS: actual Windows face detection/identification combos show localized aliases and preserve all original model values in both languages.'
    $configureModel = $assembly.GetType('HshVisionLab.ModelComboBoxNames', $true).GetMethod('Configure', [Reflection.BindingFlags]'Static,NonPublic')
    $otherNames = Get-Content (Join-Path $workspace 'HshDetectionEngin.Abstractions/Models/palm-vehicle-model-names.json') -Raw | ConvertFrom-Json -AsHashtable
    foreach ($persian in @($true, $false)) {
        $languageProperty.SetValue($null, [Enum]::Parse($languageProperty.PropertyType, $(if ($persian) { 'Persian' } else { 'English' })))
        foreach ($stem in $otherNames.Keys) {
            $name = $otherNames[$stem]
            $comboModel = [Windows.Forms.ComboBox]::new()
            try {
                $comboModel.DropDownStyle = [Windows.Forms.ComboBoxStyle]::DropDownList
                [void]$configureModel.Invoke($null, @($comboModel, $name.capability))
                $file = $stem + '.onnx'
                [void]$comboModel.Items.Add($file)
                [void]$comboModel.Items.Add('')
                $comboModel.SelectedItem = $file
                $label = if ($persian) { $name.fa } else { $name.en }
                if ($comboModel.SelectedItem -cne $file -or $comboModel.GetItemText($file) -cne $label) { throw 'Another model combo label or original value changed unexpectedly.' }
                if ([HshDetectionEngin.ModelDisplayNames]::Get(('C:\private\' + $file.ToUpperInvariant()), $persian, $name.capability) -cne $label) { throw 'Other aliases must support case and path variants.' }
                $comboModel.SelectedItem = ''
                if ($comboModel.SelectedItem -cne '' -or $comboModel.GetItemText('') -cne '') { throw 'The empty model selection was renamed or replaced.' }
            } finally { $comboModel.Dispose() }
        }
    }
    foreach ($capability in @('PalmDetection', 'PalmRecognition', 'VehicleDetection', 'VehicleColor')) {
        $label = [HshDetectionEngin.ModelDisplayNames]::Get('C:\private\custom_int8.onnx', $true, $capability)
        if (!$label.EndsWith('کم‌حجم') -or $label.Contains('custom') -or $label.Contains('private')) { throw 'A custom model failed compact naming or exposed an internal path.' }
    }
    Write-Output 'PASS: actual Windows palm/object/color selectors preserve original values, localized labels, input-size aliases and the empty model selection.'
    $type = $assembly.GetType('HshVisionLab.DelayedModelToolTip', $true)
    $flags = [Reflection.BindingFlags]'Instance,NonPublic'
    $combo = [Windows.Forms.ComboBox]::new()
    [void]$combo.Items.Add('best.onnx')
    [void]$combo.Items.Add('ocr_crnn.onnx')
    $combo.SelectedIndex = 0
    $tip = [Activator]::CreateInstance($type, $flags, $null, @($combo, [Func[bool]] { $true }), $null)
    try {
        $timer = $type.GetField('_timer', $flags).GetValue($tip)
        $nativeTip = $type.GetField('_tip', $flags).GetValue($tip)
        if ($timer.Interval -ne 10000 -or $nativeTip.GetToolTip($combo)) { throw 'Unexpected immediate tooltip or dwell duration.' }
        foreach ($eventName in @('OnMouseLeave', 'OnMouseDown', 'OnLeave', 'OnDropDown')) {
            [void]$type.GetMethod('Enter', $flags).Invoke($tip, @($combo, [EventArgs]::Empty))
            if (!$timer.Enabled) { throw 'Hover did not start a fresh delay.' }
            $eventArgs = if ($eventName -eq 'OnMouseDown') {
                [Windows.Forms.MouseEventArgs]::new([Windows.Forms.MouseButtons]::Left, 1, 0, 0, 0)
            } else { [EventArgs]::Empty }
            [void]$combo.GetType().GetMethod($eventName, $flags).Invoke($combo, @($eventArgs))
            if ($timer.Enabled) { throw 'Leaving or interacting did not cancel the pending tooltip.' }
        }
        [void]$type.GetMethod('Enter', $flags).Invoke($tip, @($combo, [EventArgs]::Empty))
        $combo.SelectedIndex = 1
        if ($timer.Enabled -or $combo.SelectedItem -cne 'ocr_crnn.onnx') { throw 'Selection change failed to cancel or changed the stored value.' }
        if ([HshDetectionEngin.PlateModelDisplayNames]::OriginalName('C:\private\best.onnx?ignored=value') -cne 'best.onnx') { throw 'Tooltip name exposed more than the filename.' }
        $tip.Dispose()
        if ($timer.Enabled) { throw 'Disposal left a timer running.' }
        Write-Output 'PASS: Windows tooltip waits 10000 ms, has no automatic title, cancels on leave/click/open/change, preserves selection and disposes its timer.'
    } finally { $tip.Dispose(); $combo.Dispose() }
} finally { [AppDomain]::CurrentDomain.remove_AssemblyResolve($resolver) }
