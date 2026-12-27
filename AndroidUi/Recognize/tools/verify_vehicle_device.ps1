[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Adb,
    [Parameter(Mandatory)] [string] $Device
)
$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$reportRoot = Join-Path $projectRoot 'artifacts\reports'
$uiPath = Join-Path $reportRoot 'vehicle-live-window.xml'
$packageName = 'ir.hshvision.recognize'
$deviceXml = '/data/local/tmp/recognize-vehicle-check.xml'
New-Item -ItemType Directory -Force -Path $reportRoot | Out-Null

function Invoke-Device([string[]] $DeviceArguments) {
    & $Adb -s $Device @DeviceArguments 2>&1 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Vehicle device verification command failed.' }
}
function Read-VehicleUi {
    Invoke-Device @('shell', 'uiautomator', 'dump', $deviceXml)
    Invoke-Device @('pull', $deviceXml, $uiPath)
    [xml] $screenState = [IO.File]::ReadAllText($uiPath)
    if (-not @($screenState.SelectNodes('//node') | Where-Object { $_.package -eq $packageName }).Count) {
        throw 'Unlock the phone and keep Recognize visible for verification.'
    }
    return $screenState
}
function Get-AppText([xml] $ScreenState) {
    return @($ScreenState.SelectNodes('//node') | Where-Object { $_.package -eq $packageName } | ForEach-Object { $_.text })
}
function Tap-Control([xml] $ScreenState, [string] $Label) {
    $targetNode = $ScreenState.SelectNodes('//node') | Where-Object {
        $_.package -eq $packageName -and ($_.text -eq $Label -or $_.'content-desc' -eq $Label)
    } | Select-Object -First 1
    if (-not $targetNode) { throw ('Required app control is not visible: ' + $Label) }
    while ($targetNode -and $targetNode.clickable -ne 'true') { $targetNode = $targetNode.ParentNode }
    if (-not $targetNode) { throw 'Required app control is not clickable.' }
    $box = [regex]::Matches($targetNode.bounds, '\d+') | ForEach-Object { [int] $_.Value }
    Invoke-Device @('shell', 'input', 'tap', [string][int](($box[0] + $box[2]) / 2), [string][int](($box[1] + $box[3]) / 2))
}
function Wait-Running {
    Invoke-Device @('shell', 'input', 'keyevent', 'KEYCODE_WAKEUP')
    for ($attempt = 0; $attempt -lt 6; $attempt++) {
        Start-Sleep -Seconds 1
        $screenState = Read-VehicleUi
        $visibleText = Get-AppText $screenState
        if ($visibleText -contains 'تشخیص انجام نشد') { throw 'Actual live vehicle inference failed.' }
        if ($visibleText -contains 'در حال تشخیص' -or @($visibleText | Where-Object { $_ -match '^[۰-۹0-9]+ خودرو$' }).Count) {
            return $screenState
        }
    }
    throw 'Live inference did not become ready in time.'
}

try {
    Invoke-Device @('shell', 'input', 'keyevent', 'KEYCODE_WAKEUP')
    Invoke-Device @('shell', 'am', 'force-stop', $packageName)
    Invoke-Device @('shell', 'am', 'start', '-n', "$packageName/.MainActivity")
    Start-Sleep -Seconds 3
    $screenState = Read-VehicleUi
    if ((Get-AppText $screenState) -contains 'خودرو') { Tap-Control $screenState 'خودرو' }
    $screenState = Wait-Running
    if ((Get-AppText $screenState) -notcontains 'محل صدور') { throw 'Plate issuing-place field is missing.' }
    if ((Get-AppText $screenState) -contains 'دوربین جلو') {
        Tap-Control $screenState 'تعویض دوربین'
        $screenState = Wait-Running
    }
    if ((Get-AppText $screenState) -notcontains 'دوربین پشت') { throw 'Rear preview is not selected.' }
    Write-Output 'PASS: rear-camera frames reach real inference and the vehicle screen.'

    Tap-Control $screenState 'تعویض دوربین'
    $screenState = Wait-Running
    if ((Get-AppText $screenState) -notcontains 'دوربین جلو') { throw 'Front-camera switch failed.' }
    Write-Output 'PASS: inference resumes after switching to the front camera.'

    Tap-Control $screenState 'تعویض دوربین'
    $screenState = Wait-Running
    if ((Get-AppText $screenState) -notcontains 'دوربین پشت') { throw 'Return to rear camera failed.' }
    Write-Output 'PASS: inference resumes after returning to the rear camera.'

    Invoke-Device @('shell', 'input', 'keyevent', 'KEYCODE_HOME')
    Start-Sleep -Seconds 1
    Invoke-Device @('shell', 'input', 'keyevent', 'KEYCODE_WAKEUP')
    Invoke-Device @('shell', 'am', 'start', '-n', "$packageName/.MainActivity")
    $screenState = Wait-Running
    Write-Output 'PASS: inference resumes after background/foreground transition.'

    [ordered]@{
        project = 'Recognize'; version = '0.1.2'; liveRearCamera = 'passed'; frontCameraSwitch = 'passed'
        issuingPlaceField = 'passed'
        returnToRearCamera = 'passed'; backgroundResume = 'passed'; cameraImagesStored = $false
        leftOpen = 'VehicleDetectionScreen with rear camera'
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $reportRoot 'vehicle-live-device.json') -Encoding utf8
} finally {
    Invoke-Device @('shell', 'rm', '-f', $deviceXml)
    if (Test-Path -LiteralPath $uiPath) { Remove-Item -LiteralPath $uiPath }
}
