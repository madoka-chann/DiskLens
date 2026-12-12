[CmdletBinding()]
param([switch]$Test,[switch]$Publish,[switch]$RecycleTest)
$ErrorActionPreference='Stop'
Push-Location -LiteralPath $PSScriptRoot
$originalTestDirectory=$env:DISKLENS_TEST_DIR
try {
    function Invoke-DiskLensBuild {
        & dotnet @args
        if($LASTEXITCODE -ne 0){throw "dotnet $($args[0]) failed ($LASTEXITCODE)"}
    }
    function Test-DiskLensWindow {
        param([string]$Path,[string]$Language)
        $options=if($Language -eq 'en'){'--ui-test --en --dark'}else{'--ui-test --zh'}
        $process=Start-Process -FilePath $Path -ArgumentList $options -PassThru -WindowStyle Hidden -Wait
        $log=Join-Path (Split-Path -Path $Path -Parent) "test-output\$Language-ui.txt"
        if($process.ExitCode -ne 0 -or !(Test-Path -LiteralPath $log) -or (Get-Content -LiteralPath $log -Tail 1) -ne 'UI PASS'){
            throw "Desktop rendering failed. Check $log"
        }
        Write-Host "UI PASS $Language"
    }
    Invoke-DiskLensBuild restore DiskLens.slnx --locked-mode
    Invoke-DiskLensBuild build DiskLens.slnx -c Release --no-restore
    $gui=Join-Path $PSScriptRoot 'Desktop\bin\Release\net10.0-windows\win-x64\DiskLens.exe'
    if($Publish){
        foreach($project in 'Desktop','Cli'){
            Invoke-DiskLensBuild publish $project -c Release -r win-x64 --self-contained true '-p:RestoreLockedMode=true' -o bin\publish
        }
        $gui=Join-Path $PSScriptRoot 'bin\publish\DiskLens.exe'
        & .\bin\publish\smd.exe --version
        if($LASTEXITCODE -ne 0){ throw 'smd smoke test failed' }
    }
    if($Test -or $RecycleTest){
        $base=if($originalTestDirectory){$originalTestDirectory}else{[IO.Path]::GetTempPath()}
        $base=[IO.Path]::GetFullPath($base).TrimEnd('\')
        $scratch=Join-Path $base ('disklens-scratch-'+[Guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $scratch | Out-Null
        $env:DISKLENS_TEST_DIR=$scratch
        $extra=@()
        if($RecycleTest){ $extra+='--recycle' }
        Invoke-DiskLensBuild run --project Tests --no-build -c Release -- @extra
        $resolved=(Resolve-Path -LiteralPath $scratch).Path
        if($resolved -ne $scratch -or [IO.Path]::GetDirectoryName($resolved) -ne $base -or [IO.Path]::GetFileName($resolved) -notmatch '^disklens-scratch-[a-f0-9]{32}$'){throw 'Unexpected test path'}
        if(((Get-Item -LiteralPath $resolved -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -or (Get-ChildItem -LiteralPath $resolved -Force -Recurse -Attributes ReparsePoint | Select-Object -First 1)){throw 'Unexpected link in test output'}
        Remove-Item -LiteralPath $resolved -Recurse -Force
        Test-DiskLensWindow $gui 'zh'
        Test-DiskLensWindow $gui 'en'
    }
    if($Publish){
        $out=Join-Path $PSScriptRoot "bin\release"
        New-Item -ItemType Directory -Path $out -Force | Out-Null
        $version=([xml](Get-Content -Raw -LiteralPath Directory.Build.props)).Project.PropertyGroup[0].Version
        $zip=Join-Path $out "DiskLens-$version-Windows-x64.zip"
        $files=@('bin\publish\DiskLens.exe','bin\publish\smd.exe','LICENSE','LICENSE-upstream.txt','licenses','README.md','README.en.md','docs')
        Compress-Archive -LiteralPath $files -DestinationPath $zip -CompressionLevel Optimal -Force
        Copy-Item -LiteralPath $files[0],$files[1] -Destination $out -Force
        $digests=foreach($file in @("$out\DiskLens.exe","$out\smd.exe",$zip)){
            $hash=Get-FileHash -LiteralPath $file -Algorithm SHA256
            $hash.Hash.ToLowerInvariant()+'  '+[IO.Path]::GetFileName($file)
        }
        [IO.File]::WriteAllLines("$out\SHA256SUMS.txt",[string[]]$digests,[Text.UTF8Encoding]::new($false))
        $digests
    }
}finally{
    $env:DISKLENS_TEST_DIR=$originalTestDirectory
    Pop-Location
}
