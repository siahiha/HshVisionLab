# Run after building HshVisionLab with --artifacts-path .codex-build/verify.
# No form is shown and no camera, model, database or saved settings are opened.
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
    $formType = $assembly.GetType('HshVisionLab.ParkingForm', $true)
    $flags = [Reflection.BindingFlags]'Instance,NonPublic'
    $language = $assembly.GetType('HshVisionLab.UiLocalization', $true).GetProperty('Current', [Reflection.BindingFlags]'Static,Public')
    $unusedFile = Join-Path $workspace ('.codex-build/verify/unused-' + [Guid]::NewGuid().ToString('N') + '.json')
    $store = [HshDetectionEngin.ParkingStore]::new([string]$unusedFile, $null, $null, $null)
    foreach ($persian in @($true, $false)) {
        $language.SetValue($null, [Enum]::Parse($language.PropertyType, $(if ($persian) { 'Persian' } else { 'English' })))
        $form = $formType.GetConstructors($flags)[0].Invoke([object[]]@($store, $null, $null, $null))
        try {
            $footer = $formType.GetField('_footer', $flags).GetValue($form)
            $button = $formType.GetField('_discover', $flags).GetValue($form)
            $inputs = $formType.GetField('_discoveryInputs', $flags).GetValue($form)
            if ($button.Parent -ne $footer -or $inputs.Parent -ne $footer -or $footer.Dock -ne [Windows.Forms.DockStyle]::Bottom) { throw 'Discovery actions left the shared bottom footer.' }
            $direction = if ($persian) { [Windows.Forms.FlowDirection]::LeftToRight } else { [Windows.Forms.FlowDirection]::RightToLeft }
            if ($footer.FlowDirection -ne $direction) { throw 'Footer alignment does not match the language.' }
            $label = $formType.GetField('_discoveryLabel', $flags).GetValue($form)
            $start = $formType.GetField('_discoveryStart', $flags).GetValue($form)
            $duration = $formType.GetField('_discoveryDuration', $flags).GetValue($form)
            if ($label.Text -ne 'A' -or $start.Value -ne 1 -or $duration.Value -ne 10 -or $duration.Minimum -ne 5 -or $duration.Maximum -ne 30) { throw 'Discovery defaults or bounds are incorrect.' }
            if ($button.Text -cne $(if ($persian) { 'تعریف خودکار' } else { 'Auto define' })) { throw 'Discovery command is not localized.' }
            $tabs = $formType.GetField('_editTabs', $flags).GetValue($form)
            $formType.GetMethod('UpdateDiscoveryCommands', $flags).Invoke($form, @($false))
            if ($button.Visible -or $inputs.Visible) { throw 'An inactive tab published discovery actions.' }
            $cts = [Threading.CancellationTokenSource]::new()
            try {
                $formType.GetField('_discovery', $flags).SetValue($form, $cts)
                $formType.GetMethod('UpdateDiscoveryCommands', $flags).Invoke($form, @($true))
                if ($inputs.Enabled -or $tabs.Enabled -or !$button.Enabled) { throw 'Running discovery failed to lock inputs or enable Stop.' }
                if ($button.Text -cne $(if ($persian) { 'توقف' } else { 'Stop' })) { throw 'The Stop command is missing.' }
                $formType.GetMethod('CancelPreview', $flags).Invoke($form, @())
                if (!$cts.IsCancellationRequested) { throw 'Closing an edit did not cancel discovery.' }
            } finally { $formType.GetField('_discovery', $flags).SetValue($form, $null); $cts.Dispose() }
        } finally { $form.Dispose() }
    }
    Write-Output 'PASS: Windows discovery defaults, localized footer, active tab actions, input locking and cancellation in both languages.'
    $canvasType = $assembly.GetType('HshVisionLab.ParkingCanvas', $true)
    $canvas = [Activator]::CreateInstance($canvasType, $true)
    try {
        $boxes = [HshDetectionEngin.ParkingBox[]]@(
            [HshDetectionEngin.ParkingBox]::new(.1, .2, .3, .5, 2, .9),
            [HshDetectionEngin.ParkingBox]::new(.55, .2, .3, .5, 2, .9))
        $sample = [HshDetectionEngin.ParkingSample]::new([DateTime]::UtcNow, [DateTime]::UtcNow, 'ok', $boxes, [HshDetectionEngin.ParkingSpotState[]]@(), $null)
        $visible = $canvasType.GetField('_visibleBoxes', $flags).GetValue($canvas)
        $canvas.ShowDetections($sample)
        if ($visible.Count -ne 2) { throw 'A camera without places hid its detections.' }
        $spots = [HshDetectionEngin.ParkingSpot[]]@([HshDetectionEngin.ParkingSpot]::new('a', 'A1', .25, .45))
        $canvas.SetSpots($spots)
        if ($visible.Count -ne 1) { throw 'Normal monitoring lost its place filter.' }
        $canvas.Editing = $true
        $canvas.SetSpots($spots)
        if ($visible.Count -ne 2) { throw 'Editing hid an unmatched detection.' }
        $canvas.SetVehicleBoxesVisible($false)
        if ($visible.Count -ne 0) { throw 'The visibility preference was ignored.' }
        $canvas.Editing = $false
        $canvas.SetSpots([HshDetectionEngin.ParkingSpot[]]@())
        $canvas.SetVehicleBoxesVisible($true)
        if ($visible.Count -ne 2) { throw 'Recreating an empty camera hid its detections.' }
        Write-Output 'PASS: Windows detections before place creation, unmatched editing boxes, recreated cameras and visibility preference.'
    } finally { $canvas.Dispose() }
} finally { [AppDomain]::CurrentDomain.remove_AssemblyResolve($resolver) }
