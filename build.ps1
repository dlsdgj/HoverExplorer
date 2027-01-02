$ErrorActionPreference = "Continue"
# 源码即本仓库根目录（脚本随仓库走，任何机器克隆后直接可编）
$src = $PSScriptRoot
$out = "$src\HoverExplorer.exe"

function Find-Gac($name) {
    $hits = Get-ChildItem 'C:\Windows\Microsoft.NET\assembly' -Recurse -Filter $name -ErrorAction SilentlyContinue
    $g64 = $hits | Where-Object { $_.FullName -like '*GAC_64*' } | Select-Object -First 1
    if ($g64) { return $g64.FullName }
    $gmsil = $hits | Where-Object { $_.FullName -like '*GAC_MSIL*' } | Select-Object -First 1
    if ($gmsil) { return $gmsil.FullName }
    return $null
}

$refs = @(
    'System.Windows.Forms.dll','System.Drawing.dll','System.dll','System.Core.dll','Accessibility.dll',
    'System.IO.Compression.FileSystem.dll','System.IO.Compression.dll'
)
$gacRefs = @('UIAutomationClient','UIAutomationTypes','PresentationCore','PresentationFramework','WindowsBase','WindowsFormsIntegration','System.Xaml')
foreach ($g in $gacRefs) {
    $p = Find-Gac "$g.dll"
    if (-not $p) { Write-Output "MISSING: $g"; exit 2 }
    $refs += $p
}

if (Test-Path $out) { Set-ItemProperty $out -Name IsReadOnly -Value $false }
$srcFiles = @('ArkeSupport.cs','RustyFilesSupport.cs','AssemblyInfo.cs','AudioArtwork.cs','AudioChip.cs','CardPalette.cs','Config.cs','CullTrayForm.cs','DialogSupport.cs','EntryListForm.cs','EntryListPrototype.cs','IMediaSession.cs','MciAudioSession.cs','FfmpegAudioSession.cs','FfmpegDownload.cs','GeneratorLinks.cs','ExplorerSupport.cs','ExplorerUia.cs','HoverSources.cs','I18n.cs','LinkAssets.cs','Ingest.cs','MediaDecoder.cs','MediaPreview.cs','NativeMethods.cs','NoteBlockPanel.cs','PaletteListForm.cs','PerchSupport.cs','PinCardForm.cs','PopupForm.cs','PreviewProvider.cs','Program.cs','RemoteReader.cs','ScreenColorPicker.cs','SettingsForm.cs','ShellContextMenu.cs','SlimScrollBar.cs','TcSupport.cs','Win11.cs','WaveDecoder.cs','WpfControls.cs','WpfSettingsBinding.cs','WpfSettingsWindow.cs','WpfTriggerZoneEditor.cs','ColumnBuffer.cs','ColumnEditor.cs') | ForEach-Object { "$src\$_" }

# WPF 设置面板：XAML 作为嵌入资源，运行时由 XamlReader 加载（无需 XAML 编译/MSBuild）
$xamlDir = "$src\WpfSettings"
$xamlRes = @(
    @('Themes\Light.xaml', 'Light.xaml'),
    @('Themes\Dark.xaml',  'Dark.xaml'),
    @('Styles.xaml',       'Styles.xaml'),
    @('Pages1.xaml',       'Pages1.xaml'),
    @('Pages2.xaml',       'Pages2.xaml'),
    @('Shell.xaml',        'Shell.xaml')
) | ForEach-Object { '/resource:' + (Join-Path $xamlDir $_[0]) + ',HoverExplorer.Wpf.Xaml.' + $_[1] }

& 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe' /nologo /target:winexe /win32icon:"$src\app.ico" /win32manifest:"$src\app.manifest" /out:$out /resource:"$src\donate_qr.png",HoverExplorer.donate_qr.png /resource:"$src\default_cover.png",HoverExplorer.default_cover.png ($refs | ForEach-Object { "/r:$_" }) $xamlRes $srcFiles
if ($LASTEXITCODE -eq 0) { Write-Output "BUILD OK" } else { Write-Output "BUILD FAIL"; exit 1 }

$fixerOut = "$src\Mp3Fixer.exe"
& 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe' /nologo /target:winexe /out:$fixerOut /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.dll /r:System.Core.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll "$src\Mp3Fixer.cs"
if ($LASTEXITCODE -eq 0) { Write-Output "FIXER OK" } else { Write-Output "FIXER FAIL"; exit 1 }
