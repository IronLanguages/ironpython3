#!/usr/bin/env pwsh
[CmdletBinding()]
Param(
    [Parameter(Position=1)]
    [String] $target = "build",
    [String] $configuration = "Release",
    [String[]] $frameworks=@('net462','net8.0','net10.0'),
    [String] $platform = $null,  # auto-detect
    [switch] $runIgnored,
    [int] $jobs = [System.Environment]::ProcessorCount
)

$ErrorActionPreference="Continue"

[int] $global:Result = 0
[bool] $global:isUnix = [System.Environment]::OSVersion.Platform -eq [System.PlatformID]::Unix

$_BASEDIR = Split-Path -Path $MyInvocation.MyCommand.Definition -Parent

function Main([String] $target, [String] $configuration) {
    # verify that the DLR submodule has been initialized
    if(![System.Linq.Enumerable]::Any([System.IO.Directory]::EnumerateFileSystemEntries([System.IO.Path]::Combine($_BASEDIR, "src/dlr")))) {
        if(Get-Command git -ErrorAction SilentlyContinue) {
            & git submodule update --init
        } else {
            Write-Error "Please initialize the DLR submodule (the equivalent of `git submodule update --init` for your Git toolset"
            $global:Result = -1
            return
        }
    }

    dotnet msbuild Build.proj /m /t:$target /p:Configuration=$configuration /verbosity:minimal /nologo /p:Platform="Any CPU" /bl:build-$target-$configuration.binlog
    # use the exit code of msbuild as the exit code for this script
    $global:Result = $LastExitCode
}

function GenerateRunSettings([String] $framework, [String] $platform, [String] $configuration, [bool] $runIgnored) {
    [System.Xml.XmlDocument]$doc = New-Object System.Xml.XmlDocument

#   <RunSettings>
#     <RunConfiguration>
#       <TargetPlatform>x64</TargetPlatform>
#     </RunConfiguration>
#     <TestRunParameters>
#       <Parameter name="FRAMEWORK" value="net462" />
#       <Parameter name="CONFIGURATION" value="Release" />
#     </TestRunParameters>
#     <NUnit>
#       <Verbosity>-1</Verbosity>
#     </NUnit>
#   </RunSettings>

    $dec = $doc.CreateXmlDeclaration("1.0","UTF-8",$null)
    $doc.AppendChild($dec) | Out-Null

    $runSettings = $doc.CreateElement("RunSettings")

    $runConfiguration = $doc.CreateElement("RunConfiguration")
    $runSettings.AppendChild($runConfiguration) | Out-Null
    if ($platform) {
        $targetPlatform = $doc.CreateElement("TargetPlatform")
        $targetPlatform.InnerText = $platform
        $runConfiguration.AppendChild($targetPlatform) | Out-Null
    }
    if ($framework -eq "net462" -and $global:isUnix) {
        # Mono can segfault in AppDomain.Unload at the end of a run
        $disableAppDomain = $doc.CreateElement("DisableAppDomain")
        $disableAppDomain.InnerText = "true"
        $runConfiguration.AppendChild($disableAppDomain) | Out-Null
    }

    $testRunParameters = $doc.CreateElement("TestRunParameters")
    $runSettings.AppendChild($testRunParameters) | Out-Null

    $parameter = $doc.CreateElement("Parameter")
    $parameter.SetAttribute("name", "FRAMEWORK")
    $parameter.SetAttribute("value", $framework)
    $testRunParameters.AppendChild($parameter) | Out-Null

    $parameter = $doc.CreateElement("Parameter")
    $parameter.SetAttribute("name", "CONFIGURATION")
    $parameter.SetAttribute("value", $configuration)
    $testRunParameters.AppendChild($parameter) | Out-Null

    if($runIgnored) {
        $parameter = $doc.CreateElement("Parameter")
        $parameter.SetAttribute("name", "RUN_IGNORED")
        $parameter.SetAttribute("value", "true")
        $testRunParameters.AppendChild($parameter) | Out-Null
    }

    $nunit = $doc.CreateElement("NUnit")
    $runSettings.AppendChild($nunit) | Out-Null
    $verbosity = $doc.CreateElement("Verbosity")
    $verbosity.InnerText = "-1"
    $nunit.AppendChild($verbosity) | Out-Null

    $doc.AppendChild($runSettings) | Out-Null

    $fileName = [System.IO.Path]::Combine($_BASEDIR, "tests", "IronPython.Tests", "runsettings.$framework.xml")
    $doc.Save($fileName)
    return $fileName
}

function RunTestTasksInForeground($tasks) {
    $failedTests = @()
    foreach ($task in $tasks) {
        & dotnet test $task.params
        Write-Host
        if($LastExitCode -ne 0) {
            $global:Result = $LastExitCode
            Write-Host -ForegroundColor Red "$($task.name) failed"
            $failedTests += $task.name
        } else {
            Write-Host "$($task.name) succeeded"
        }
        if ($failedTests) {
            Write-Host -ForegroundColor Red "$($failedTests.Count) test task(s) failed: $($failedTests -Join ", ")"
        }
        Write-Host
    }
}

function RunTestTasks($tasks) {
    $maxJobs = $jobs
    if ($tasks.Count -lt $maxJobs) {
        $maxJobs = $tasks.Count
    }

    $testScript = {
        Set-Location $using:_BASEDIR
        [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
        & dotnet test $args
        # pass the status out in case of failure
        if($LastExitCode -ne 0) {
            throw $LastExitCode
        }
    }

    # create initial jobs
    $bgJobs = @{}
    $nextJob = 0
    try {
        for ($i = 0; $i -lt $maxJobs; $i++) {
            $j = Start-Job -ScriptBlock $testScript -ArgumentList $tasks[$nextJob].params
            $bgJobs[$j] = $nextJob;
            $nextJob += 1
        }

        $failedTests = @()
        while ($bgJobs.values.Count -gt 0) {
            $finished = Wait-Job -Any -Timeout 10 -Job @($bgJobs.keys)

            # redirect output
            foreach ($j in $bgJobs.keys) {
                Receive-Job $j | ForEach-Object { "$($tasks[$bgJobs.$j].name)  $_" }
            }

            # clean up finished jobs and create new ones
            if ($null -ne $finished) {
                $testName = $tasks[$bgJobs.$finished].name
                Write-Host
                if ($finished.State -eq 'Failed') {
                    Write-Host -ForegroundColor Red  "$testName failed"
                    $global:Result = $finished.ChildJobs[0].JobStateInfo.Reason.ErrorRecord.TargetObject
                    $failedTests += $testName
                } else {
                    Write-Host "$testName succeeded"
                }

                $bgJobs.Remove($finished)
                Remove-Job $finished
                if ($nextJob -lt $tasks.Count) {
                    $j = Start-Job -ScriptBlock $testScript -ArgumentList $tasks[$nextJob].params
                    $bgJobs[$j] = $nextJob;
                    $nextJob += 1
                }
                Write-Host "$($bgJobs.Count) jobs running: $(($bgJobs.values | ForEach-Object {$tasks[$_].name}) -Join ", ")"
                Write-Host "$($tasks.Count - $nextJob) jobs pending: $(($nextJob..$tasks.Count | ForEach-Object {$tasks[$_].name}) -Join ", ")"
                if ($failedTests) {
                    Write-Host -ForegroundColor Red  "$($failedTests.Count) jobs failed: $($failedTests -Join ", ")"
                }
                Write-Host
            }
        }
    } finally {
        # on Ctrl+C, the jobs and the test processes they started would otherwise keep running
        if ($bgJobs.Count -gt 0) {
            Write-Host -ForegroundColor Yellow "Stopping $($bgJobs.Count) running job(s)"
            $bgJobs.Keys | Stop-Job
            $bgJobs.Keys | Remove-Job
        }
    }
}

function Test([String] $target, [String] $configuration, [String[]] $frameworks, [String] $platform) {
    Write-Host "Scheduling Test Tasks"
    Write-Host

    # TODO: remove once Microsoft.Testing.Platform ships the fix for https://github.com/microsoft/testfx/issues/12713
    # (its telemetry thread crashes the test host at exit on Mono)
    $env:TESTINGPLATFORM_TELEMETRY_OPTOUT = "1"

    $tasks = @()
    foreach ($framework in $frameworks) {
        # generate the runsettings file for the settings
        $runSettings = GenerateRunSettings $framework $platform $configuration $runIgnored

        function createTask($filtername, $filter) {
            [Object[]] $args = @('--project', "$_BASEDIR/tests/IronPython.Tests/IronPython.Tests.csproj", '-f', "$framework", '-c', "$configuration", '--no-build', '--output', 'Detailed', '--show-stdout', 'All', '--show-stderr', 'All', '--report-trx', '--report-trx-filename', "$filtername-$framework-$configuration-result.trx", '--results-directory', "$_BASEDIR/tests/IronPython.Tests/TestResults", '--settings', "$runSettings", '--filter', "$filter");
            Write-Host "Enqueue [$framework $filtername]:"
            Write-Host "dotnet test $args"
            Write-Host
            return @{ name = "[$framework $filtername]"; params = $args }
        }

        $filter = $target

        switch ($filter.ToLower()) {
            "all"        {
                $tasks += createTask "ironpython" "TestCategory=IronPython"
                $tasks += createTask "cpython" "TestCategory=CPython"
                $tasks += createTask "cs" "TestCategory!=IronPython&TestCategory!=CPython"
            }
            "ironpython" { $tasks += createTask "ironpython" "TestCategory=IronPython" }
            "cpython"    { $tasks += createTask "cpython" "TestCategory=CPython" }
            default      {
                if ($filter.ToLower().StartsWith('ironpython')) {
                    $tasks += createTask "query" "TestCategory=IronPython&Name=$framework.IronPython$($filter.Substring(10))"
                } elseif ($filter.ToLower().StartsWith('cpython')) {
                    $tasks += createTask "query" "TestCategory=CPython&Name=$framework.CPython$($filter.Substring(7))"
                } else {
                    $tasks += createTask "query" $filter
                }
            }
        }
    }

    if ($jobs -eq 0) {
        RunTestTasksInForeground $tasks
    } else {
        RunTestTasks $tasks
    }
}

function Ngen([String] $configuration) {
    if ($global:isUnix) {
        Write-Warning "ngen is only available on Windows"
        return
    }

    $binDir = [System.IO.Path]::Combine($_BASEDIR, "bin", $configuration, "net462")
    $frameworkDir = [System.IO.Path]::Combine($env:SystemRoot, "Microsoft.NET")

    # ipy.exe is AnyCPU so ngen needs to match the bitness of the process it will run as
    $targets = @(
        @{ exe = "ipy.exe"; framework = $(if ([System.Environment]::Is64BitOperatingSystem) { "Framework64" } else { "Framework" }) },
        @{ exe = "ipy32.exe"; framework = "Framework" }
    )

    foreach ($target in $targets) {
        $exePath = [System.IO.Path]::Combine($binDir, $target.exe)
        if (!(Test-Path $exePath)) {
            Write-Error "Could not find $exePath, build the $configuration configuration first"
            $global:Result = -1
            return
        }

        $ngen = [System.IO.Path]::Combine($frameworkDir, $target.framework, "v4.0.30319", "ngen.exe")

        # installing the exe also compiles its static dependencies (IronPython, Microsoft.Scripting, etc.),
        & $ngen install $exePath /nologo
        if ($LastExitCode -ne 0) { $global:Result = $LastExitCode }

        # but modules loaded at runtime have to be listed explicitly and bound using the exe's configuration
        $assemblies = @([System.IO.Path]::Combine($binDir, "IronPython.Modules.dll")) + @(Get-ChildItem -Path ([System.IO.Path]::Combine($binDir, "DLLs")) -Filter "IronPython.*.dll" | ForEach-Object { $_.FullName })
        foreach ($assembly in $assemblies) {
            & $ngen install $assembly /ExeConfig:$exePath /nologo
            if ($LastExitCode -ne 0) { $global:Result = $LastExitCode }
        }
    }
}

function ReadyToRun([String] $configuration, [String[]] $frameworks) {
    foreach ($framework in $frameworks) {
        if ($framework -eq "net462") {
            Write-Warning "ReadyToRun is not available for $framework, use the ngen target instead"
            continue
        }

        $binDir = [System.IO.Path]::Combine($_BASEDIR, "bin", $configuration, $framework)
        $workDir = [System.IO.Path]::Combine($_BASEDIR, "obj", "ReadyToRun", $configuration, $framework)
        $publishDir = [System.IO.Path]::Combine($workDir, "publish")

        # publishing for a specific runtime also produces runtime specific deps.json/runtimeconfig.json files
        # so build and publish to a separate folder and only copy the precompiled assemblies over the portable build
        dotnet publish ([System.IO.Path]::Combine($_BASEDIR, "src", "executables", "IronPython.Console", "IronPython.Console.csproj")) -c $configuration -f $framework --use-current-runtime --self-contained false -p:PublishReadyToRun=true "-p:BaseOutputPath=$([System.IO.Path]::Combine($workDir, "build"))/" -o $publishDir -nologo -v minimal
        if ($LastExitCode -ne 0) {
            $global:Result = $LastExitCode
            continue
        }

        foreach ($assembly in @("ipy.dll", "IronPython.dll", "IronPython.Modules.dll", "Microsoft.Dynamic.dll", "Microsoft.Scripting.dll", "Microsoft.Scripting.Metadata.dll")) {
            Copy-Item -Path ([System.IO.Path]::Combine($publishDir, $assembly)) -Destination $binDir -Force
        }
    }
}

function Purge() {
    Main "Clean" "Release"
    Main "Clean" "Debug"

    Write-Verbose "Deleting ""obj"" directories..."
    Get-ChildItem -Name "obj" -Directory -Path "$_BASEDIR" -Recurse | Remove-Item -Force -Recurse

    Write-Verbose "Deleting ""bin"" directories..."
    foreach ($dir in @("", (Join-Path "src" "roslyn" "IronPython.Analyzer"))) {
        if (Test-Path (Join-Path $_BASEDIR $dir "bin" -OutVariable targetPath)) {
            Remove-Item -Path $targetPath -Force -Recurse
        }
    }

    Write-Verbose "Deleting "".binlog"" files..."
    Remove-Item -Path (Join-Path $_BASEDIR "*.binlog")

    Write-Verbose "Deleting packaging artifacts..."
    foreach ($dir in @("Release", "Debug")) {
        if (Test-Path (Join-Path $_BASEDIR "dist" $dir -OutVariable targetPath)) {
            Remove-Item -Path $targetPath -Force -Recurse
        }
    }

    Write-Verbose "Deleting test run settings..."
    Remove-Item -Path (Join-Path $_BASEDIR "tests" "IronPython.Tests" "runsettings.*.xml")

    Write-Information "Done. Consider restoring dependencies." -InformationAction Continue
}

switch -wildcard ($target) {
    # general targets
    "restore"       { Main "RestoreReferences" $configuration }
    "build"         { Main "Build" $configuration }
    "clean"         { Main "Clean" $configuration }
    "stage"         { Main "Stage" $configuration }
    "package"       { Main "Package" $configuration }
    "test-*"        { Test $target.Substring(5) $configuration $frameworks $platform; break }
    "test"          { Test "all" $configuration $frameworks $platform; break }

    # utility targets
    "ngen"          { Ngen $configuration }
    "readytorun"    { ReadyToRun $configuration $frameworks }
    "purge"         { Purge }

    default { Write-Error "No target '$target'" ; Exit -1 }
}

Exit $global:Result
