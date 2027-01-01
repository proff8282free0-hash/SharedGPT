param([Parameter(Mandatory=$true)][ValidateRange(1,65535)][int]$Port)
# Simulate Sites identity against a local test Worker only. No account data is read from the Windows profile.
$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot 'obj\local-smoke'
[void][System.IO.Directory]::CreateDirectory($root)
$utf8 = [System.Text.UTF8Encoding]::new($false)
foreach ($file in 'App.xaml','app.ico','MainWindow.xaml','App.xaml.cs','Connections.cs','ClassicPanel.cs','ClassicAction.cs',
    'ClassicCommand.cs','ClassicDelivery.cs','ClassicMonitor.cs','ClassicSources.cs','ServiceEnglish.cs','Dialogs.cs','MainWindow.xaml.cs',
    'AutoUpdate.cs','ChatImages.cs','ImageChecks.cs','ComputerHelp.cs','MessageActions.cs',
    'PatchPackage.cs','PatchLauncher.cs','PatchClient.cs','PatchClientChecks.cs','PatchInstall.cs','PatchInstallChecks.cs',
    'Messages.cs','DownloadedFiles.cs','DownloadedFileIndex.cs','ChatClipboard.cs','Transfers.cs','TransferPipeline.cs','Updates.cs','RoomApi.cs','RoomManagement.cs','RoomWallpaper.cs','RoomArt.cs',
    'FileDrop.cs','FileDropChecks.cs',
    'Tutorial.cs','Guide.cs','GuideSteps.cs','TaskGuide.cs',
    'SettingsWindow.cs','Shortcuts.cs','ThemePalette.cs','AgentExecution.cs','CodexCompatibility.cs','CodexStandalone.cs','OperationReports.cs','CompatibilityChecks.cs','AgentTasks.cs','TaskInbox.cs','DuoProtocol.cs','DuoPanel.cs','DuoNote.cs','DuoFiles.cs','DuoTools.cs','DuoMachine.cs','DuoMachineUi.cs','DuoSuggestions.cs','DuoFolderUi.cs','DuoSession.cs','DuoChecks.cs','ClassicTask.cs','PeerChecks.cs','AgentTrust.cs','TaskPlan.cs','TrustedPanel.cs','SetupChecklist.cs','LocalLayout.cs','TrustedWork.cs','TrustChecks.cs','AgentReply.cs','TaskStatus.cs','LocalReports.cs',
    'VoiceWave.cs','VoiceWindow.cs','VoiceWhisper.cs','VoiceChecks.cs') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination (Join-Path $root $file) -Force
}
$source = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'ChatService.cs'))
$source = $source.Replace('ApiOrigin = Origin;', 'ApiOrigin = "http://127.0.0.1:' + $Port + '";').Replace('Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)', 'AppContext.BaseDirectory')
if ($source -notmatch 'ApiOrigin = "http://127\.0\.0\.1:' -or $source -match 'LocalApplicationData' -or $source -match 'ApiOrigin = Origin;') { throw 'Unexpected source' }
[IO.File]::WriteAllText((Join-Path $root 'ChatService.cs'),$source,$utf8)
$locale = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Language.cs'))
$locale = $locale.Replace('Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)', 'AppContext.BaseDirectory')
if ($locale -match 'LocalApplicationData' -or $locale -notmatch 'AppContext\.BaseDirectory') { throw 'Language settings must stay inside the local smoke project' }
[IO.File]::WriteAllText((Join-Path $root 'Language.cs'),$locale,$utf8)
$updates = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'UpdateUi.cs'))
$updates = $updates.Replace('Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)', 'AppContext.BaseDirectory')
if ($updates -match 'LocalApplicationData' -or $updates -notmatch 'AppContext\.BaseDirectory' -or
    $updates -notmatch 'using UpdateService = SharedChat.UpdateSmoke;') { throw 'Update checks must use local smoke settings and a fake service' }
[IO.File]::WriteAllText((Join-Path $root 'UpdateUi.cs'),$updates,$utf8)
$version = ([xml](Get-Content (Join-Path $PSScriptRoot 'SharedChat.csproj') -Raw)).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected a stable version for the smoke project' }
$proj = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <DefineConstants>SHARED_GPT_SMOKE</DefineConstants>
    <Version>RELEASE_VERSION</Version>
    <RootNamespace>SharedChat</RootNamespace>
    <StartupObject>SharedChat.Smoke</StartupObject>
  </PropertyGroup>
  <ItemGroup><Resource Include="app.ico"/></ItemGroup>
</Project>
'@
if ($env:SHARED_GPT_TEST_PREVIEW -eq '1') {
    $proj = $proj.Replace('SHARED_GPT_SMOKE</DefineConstants>', 'SHARED_GPT_SMOKE;SHARED_GPT_PREVIEW</DefineConstants>')
}
[IO.File]::WriteAllText((Join-Path $root 'Smoke.csproj'),$proj.Replace('RELEASE_VERSION',$version),$utf8)
foreach ($test in 'Smoke.cs','CommandTests.cs','CodexMigrationTests.cs') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot ($test + '.txt')) -Destination (Join-Path $root $test) -Force
}
dotnet run --project (Join-Path $root 'Smoke.csproj') -- $Port
if ($LASTEXITCODE -ne 0) { throw 'Desktop smoke failed.' }
