param(
    [Parameter(Mandatory=$true)][string]$ReleaseFolder,
    [switch]$RunChecks,
    [string]$OfflinePackages
)
# PowerShell 7. Build into a unique empty folder; never overwrite a release or a user profile.
$ErrorActionPreference='Stop'
$base=(Resolve-Path -LiteralPath $ReleaseFolder).Path
foreach ($item in @('Engine\ffprobe.exe','Engine\ffmpeg.exe','Engine\libmpv-2.dll','Engine\ggml-large-v3-turbo-q5_0.bin','Engine\silero.bin','Engine\Tri-1.8B-Translation.Q6_K.gguf','Sample\바다로 가는 기차.mp4','사용법.html')) {
    if(-not (Test-Path -LiteralPath (Join-Path $base $item) -PathType Leaf)) {throw "Missing release file $item"}
}
$project=Join-Path $PSScriptRoot 'src\MoaPlay.csproj'
$id=[Guid]::NewGuid().ToString('N')
$out=Join-Path $PSScriptRoot "build\$id\MoaPlay"
$extra=@()
if($OfflinePackages){$extra+=@('--source',(Resolve-Path -LiteralPath $OfflinePackages).Path,'-p:NuGetAudit=false')}
& dotnet restore $project --locked-mode -r win-x64 @extra
if ($LASTEXITCODE -ne 0){throw 'NuGet restore failed'}
$argsBuild=@()
if($RunChecks){$argsBuild+='-p:AuditBuild=true'}
& dotnet publish $project --no-restore -r win-x64 --self-contained true -c Release -p:UseSharedCompilation=false -o $out @argsBuild
if ($LASTEXITCODE -ne 0){throw 'Publish failed'}
foreach($name in @('Engine','Sample','Guide','Licenses','사용법.html')){
    Copy-Item -LiteralPath (Join-Path $base $name) -Recurse -Destination $out
}
if($RunChecks){
    $existingRoot=$env:MOAPLAY_TEST_ROOT
    $existingShort=$env:MOAPLAY_SHORT
    try{
        $env:MOAPLAY_SHORT='0'
        $fixture=Join-Path $PSScriptRoot 'qa\expected.json'
        if(Test-Path -LiteralPath $fixture){
            $qa=New-Item -ItemType Directory -Path (Join-Path (Split-Path -Parent (Split-Path -Parent $out)) 'qa') -Force
            Copy-Item -LiteralPath $fixture -Destination $qa.FullName
        }
        foreach($suite in @('update','captions','translation','review','automation','playorder','queue','changes','folders','works','ribbon','visits','rules','delta','health','restore','split','removal','groups','watchlist','organize','collection','inference','resume','terms','playtools','librarytools','batch','power','data','films','people','catalog','seek','scenes','ui')){
            $env:MOAPLAY_TEST_ROOT=Join-Path (Split-Path -Parent $out) "checks-$suite"
            $testOption=if($suite -eq 'scenes'){'--scene-check'}elseif($suite -eq 'ui'){'--ui-test'}else{"--$suite-check"}
            $test=Start-Process -FilePath (Join-Path $out 'MoaPlay.exe') -WorkingDirectory $out -ArgumentList $testOption -PassThru -WindowStyle Hidden
            if(-not $test.WaitForExit(300000)){throw "Test timed out. PID $($test.Id)"}
            $log=Join-Path $env:MOAPLAY_TEST_ROOT 'audit.log'
            Get-Content -LiteralPath $log -Encoding utf8
            if($test.ExitCode -ne 0 -or (Get-Content -LiteralPath $log -Tail 1 -Encoding utf8) -notmatch 'PASS$'){throw "App $suite self-test failed"}
        }
    }finally{
        $env:MOAPLAY_TEST_ROOT=$existingRoot
        $env:MOAPLAY_SHORT=$existingShort
    }
}
Write-Output "Output $out"
