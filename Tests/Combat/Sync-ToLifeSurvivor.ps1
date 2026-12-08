[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$Destination, [switch]$Check)

# 通用代码的维护源是模板工程。同步 Combat 与它依赖的自研 TimerSystem 代码/meta，不覆盖各自配置或玩法适配。
# 清单记录上次同步的哈希；目标有独立修改时停止，避免以后同步时误删用户工作。
$ErrorActionPreference = 'Stop'
$templateRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$source = Join-Path $templateRoot 'Assets/Scripts/GameplayArchitecture/Combat'
$target = Join-Path ([IO.Path]::GetFullPath($Destination)) 'Assets/Scripts/GamePlayArchitecture/Combat'
$manifestPath = Join-Path $Destination 'Tests/CombatTemplateHashes.json'
$previous = @{}
if (Test-Path -LiteralPath $manifestPath) {
    $data = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    foreach ($property in $data.PSObject.Properties) { $previous[$property.Name] = $property.Value }
}
$next = [ordered]@{}
$pending = @()
$errors = @()
$files = @()
foreach ($file in Get-ChildItem -LiteralPath $source -Recurse -File) {
    $relative = $file.FullName.Substring($source.Length + 1).Replace('\','/')
    $files += [pscustomobject]@{ Key=$relative; Source=$file.FullName; Target=(Join-Path $target $relative) }
}
foreach ($name in @('TimerSystem.cs','TimerSystem.cs.meta','TimerScheduler.cs','TimerScheduler.cs.meta','TimerScope.cs','TimerScope.cs.meta')) {
    $files += [pscustomobject]@{
        Key="Framework/$name"
        Source=(Join-Path $templateRoot "Assets/Scripts/GameplayArchitecture/Framework/$name")
        Target=(Join-Path $Destination "Assets/Scripts/GamePlayArchitecture/Framework/$name")
    }
}
foreach ($file in $files) {
    $relative = $file.Key
    $newHash = (Get-FileHash -LiteralPath $file.Source -Algorithm SHA256).Hash
    $next[$relative] = $newHash
    $destinationFile = $file.Target
    $oldHash = if (Test-Path -LiteralPath $destinationFile) { (Get-FileHash -LiteralPath $destinationFile -Algorithm SHA256).Hash } else { $null }
    if ($oldHash -eq $newHash) { continue }
    if ($Check) { $errors += "Different: $relative"; continue }
    if ($oldHash -and (-not $previous.ContainsKey($relative) -or $oldHash -ne $previous[$relative])) {
        $errors += "Target has independent edits; merge first: $relative"
    } else { $pending += [pscustomobject]@{ Source=$file.Source; Target=$destinationFile } }
}
if ($errors.Count -gt 0) { throw ($errors -join "`n") }
if ($Check) { Write-Output "Combat code matches: $($next.Count) files."; return }
foreach ($copy in $pending) {
    New-Item -ItemType Directory -Path (Split-Path -Parent $copy.Target) -Force | Out-Null
    Copy-Item -LiteralPath $copy.Source -Destination $copy.Target
}
foreach ($name in $previous.Keys) { if (-not $next.Contains($name)) { Write-Warning "Removed from source, retained at target for review: $name" } }
New-Item -ItemType Directory -Path (Split-Path -Parent $manifestPath) -Force | Out-Null
$next | ConvertTo-Json | Set-Content -LiteralPath $manifestPath -Encoding UTF8
Write-Output "Combat code synchronized: $($pending.Count) updates, $($next.Count) tracked files."
