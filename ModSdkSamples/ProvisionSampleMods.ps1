param(
    [string]$UnityRepoRoot = "C:\Dwd\DwdRender\work\neon-step1-unity",
    [string]$ModsRoot = "C:\Dwd\DwdRender\work\neon-step1-unity\out\Stage9A_Windows\Mods"
)

$ErrorActionPreference = "Stop"

# Ensure Tier 3 DLL is freshly compiled
$csproj = Join-Path $UnityRepoRoot "ModSdkSamples\Tier3OrbitalBeaconMod\Tier3OrbitalBeaconMod.csproj"
$dllOut = Join-Path $UnityRepoRoot "ModSdkSamples\Tier3OrbitalBeaconMod\bin\Release\netstandard2.1\Tier3OrbitalBeaconMod.dll"
if (-not (Test-Path $dllOut)) {
    dotnet build $csproj -c Release | Out-Null
}

function Write-Utf8File([string]$Path, [string]$Text) {
    $dir = Split-Path -Parent $Path
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    [System.IO.File]::WriteAllText($Path, $Text, (New-Object System.Text.UTF8Encoding($false)))
}

# Generate crisp 512x512 Arctic-Cyan Splinter Camo PNG
Add-Type -AssemblyName System.Drawing
function Write-ArcticCamoPng([string]$OutPath) {
    $dir = Split-Path -Parent $OutPath
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $bmp = New-Object System.Drawing.Bitmap 512, 512
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::FromArgb(255, 224, 236, 245))

    $rng = New-Object System.Random 15001
    $brushes = @(
        (New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 42, 138, 198))),
        (New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 28, 66, 98))),
        (New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 118, 210, 240))),
        (New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 245, 248, 252)))
    )

    for ($i = 0; $i -lt 95; $i++) {
        $b = $brushes[$i % $brushes.Length]
        $cx = $rng.Next(-80, 560)
        $cy = $rng.Next(-80, 560)
        $pts = [System.Drawing.Point[]]@(
            [System.Drawing.Point]::new([int]$cx, [int]$cy),
            [System.Drawing.Point]::new([int]($cx + $rng.Next(45, 160)), [int]($cy + $rng.Next(-40, 45))),
            [System.Drawing.Point]::new([int]($cx + $rng.Next(20, 140)), [int]($cy + $rng.Next(45, 150))),
            [System.Drawing.Point]::new([int]($cx - $rng.Next(15, 70)), [int]($cy + $rng.Next(30, 120)))
        )
        $g.FillPolygon($b, $pts)
    }

    # Bright cyan emblem stripe so visual verification on GLB/stock mesh is unmistakable
    $stripeBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0, 228, 255))
    $g.FillRectangle($stripeBrush, 0, 236, 512, 40)
    $darkBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 18, 32, 48))
    $g.FillRectangle($darkBrush, 0, 228, 512, 8)
    $g.FillRectangle($darkBrush, 0, 276, 512, 8)

    $g.Dispose()
    $bmp.Save($OutPath, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

if (-not (Test-Path $ModsRoot)) { New-Item -ItemType Directory -Path $ModsRoot -Force | Out-Null }

# 1. mod_t1_nuclear_heavy (External .glb + External .png skin)
$m1 = Join-Path $ModsRoot "mod_t1_nuclear_heavy"
New-Item -ItemType Directory -Path (Join-Path $m1 "models") -Force | Out-Null
Copy-Item (Join-Path $UnityRepoRoot "Assets\Stage8F\SharedAssets\LowPoly_Tank.glb") (Join-Path $m1 "models\nuclear_tank.glb") -Force
Write-ArcticCamoPng (Join-Path $m1 "textures\arctic_splinter_camo.png")
Write-Utf8File (Join-Path $m1 "mod.json") @"
{
  "id": "mod_t1_nuclear_heavy",
  "name": "核动力重坦扩展包 (Tier 1)",
  "version": "1.2.0",
  "author": "CommunityPack",
  "description": "无需Editor加载外部 .glb 核动力重型坦克与 .png 极地碎裂迷彩贴图",
  "tier": 1,
  "load_order_hint": 10,
  "default_enabled": true,
  "dependencies": [],
  "units": [
    {
      "id": "PLA_NuclearHeavy",
      "display_name": "核能重型主战坦克",
      "role": "GroundTank",
      "team_hint": 1,
      "max_hp": 920,
      "armor_mm": 210,
      "damage": 165,
      "range_mm": 38000,
      "reload_ticks": 28,
      "move_speed_mm_s": 7200,
      "weapon_name": "150mm_PlasmaMortar",
      "model_glb": "models/nuclear_tank.glb",
      "skin_png": "textures/arctic_splinter_camo.png",
      "tags": ["PLA", "Heavy", "Nuclear", "Tank", "Vehicle"]
    }
  ],
  "patches": [
    { "target": "PLA_HeavyTank", "field": "skin_png", "op": "replace", "str_value": "textures/arctic_splinter_camo.png" }
  ]
}
"@

# 2. mod_t1_air_recon (External SR-71 .glb airborne recon)
$m2 = Join-Path $ModsRoot "mod_t1_air_recon"
New-Item -ItemType Directory -Path (Join-Path $m2 "models") -Force | Out-Null
Copy-Item (Join-Path $UnityRepoRoot "Assets\Resources\SR71_Blackbird.glb") (Join-Path $m2 "models\sr71_recon.glb") -Force
Write-Utf8File (Join-Path $m2 "mod.json") @"
{
  "id": "mod_t1_air_recon",
  "name": "SR-71 高空战略侦察机 (Tier 1)",
  "version": "1.0.0",
  "author": "AeroModder",
  "description": "从磁盘加载外部 SR-71 黑鸟 .glb 模型并作为蓝方空中侦察机绕场支援",
  "tier": 1,
  "load_order_hint": 15,
  "default_enabled": true,
  "dependencies": [],
  "units": [
    {
      "id": "PLA_SR71_Recon",
      "display_name": "SR-71 黑鸟侦察机",
      "role": "AirRecon",
      "team_hint": 1,
      "max_hp": 460,
      "armor_mm": 45,
      "damage": 75,
      "range_mm": 42000,
      "reload_ticks": 20,
      "move_speed_mm_s": 22000,
      "weapon_name": "Recon_LaserPod",
      "model_glb": "models/sr71_recon.glb",
      "tags": ["PLA", "Air", "Recon"]
    }
  ]
}
"@

# 3. mod_t1_railgun_overhaul (Topological sort + Wildcard & Tag patches)
$m3 = Join-Path $ModsRoot "mod_t1_railgun_overhaul"
Write-Utf8File (Join-Path $m3 "mod.json") @"
{
  "id": "mod_t1_railgun_overhaul",
  "name": "电磁炮数值与标签大修 (Tier 1)",
  "version": "2.0.1",
  "author": "BalanceMaster",
  "description": "验证拓扑依赖排序、PLA_* 通配符与 Heavy 标签倍乘补丁及全字段溯源链",
  "tier": 1,
  "load_order_hint": 25,
  "default_enabled": true,
  "dependencies": ["mod_t1_nuclear_heavy"],
  "patches": [
    { "target": "PLA_*", "field": "weapon_name", "op": "replace", "str_value": "155mm_Railgun" },
    { "target": "PLA_HeavyTank", "field": "damage", "op": "replace", "int_value": 220 },
    { "target": "*", "target_tag": "Heavy", "field": "damage", "op": "mul", "int_value": 1350 },
    { "target": "PLA_NuclearHeavy", "field": "max_hp", "op": "add", "int_value": 180 },
    { "target": "PLA_*", "field": "tags", "op": "add_tag", "str_value": "RailgunUpgraded" }
  ]
}
"@

# 4. mod_t2_emp_vampire (Deterministic Sandbox Script)
$m4 = Join-Path $ModsRoot "mod_t2_emp_vampire"
Write-Utf8File (Join-Path $m4 "mod.json") @"
{
  "id": "mod_t2_emp_vampire",
  "name": "EMP 减速与护盾虹吸脚本 (Tier 2)",
  "version": "1.1.0",
  "author": "LogicCrafter",
  "description": "纯定点沙箱脚本：Heavy单位命中附带EMP电磁减速与伤害护盾吸收",
  "tier": 2,
  "load_order_hint": 40,
  "default_enabled": true,
  "dependencies": ["mod_t1_nuclear_heavy"],
  "scripts": ["scripts/emp_vampire.dwdscript"]
}
"@
Write-Utf8File (Join-Path $m4 "scripts\emp_vampire.dwdscript") @"
-- Tier 2 确定性沙箱脚本（全 64 位整数运算 + 2048 指令上限 + API 白名单）
hook on_hit(attacker, target, damage)
    if has_tag(attacker, "Heavy") then
        apply_slow(target, 420, 50)
        spawn_fx(target, "emp_ring")
        local drain = damage * 280 / 1000
        if drain > 0 then
            add_shield(attacker, drain)
            spawn_fx(attacker, "vamp_pulse")
        end
    end
end

hook on_kill(attacker, victim)
    if get_team(attacker) == 1 then
        heal_unit(attacker, 120)
        spawn_fx(attacker, "vamp_pulse")
    end
end
"@

# 5. mod_t3_orbital_beacon (Real Compiled netstandard2.1 C# DLL)
$m5 = Join-Path $ModsRoot "mod_t3_orbital_beacon"
New-Item -ItemType Directory -Path (Join-Path $m5 "plugins") -Force | Out-Null
Copy-Item $dllOut (Join-Path $m5 "plugins\Tier3OrbitalBeaconMod.dll") -Force
Write-Utf8File (Join-Path $m5 "mod.json") @"
{
  "id": "mod_t3_orbital_beacon",
  "name": "轨道离子信标系统 (Tier 3 C# DLL)",
  "version": "1.0.0",
  "author": "CryoCoreSDK",
  "description": "真实外部编译 netstandard2.1 C# DLL 插件：计算红方质心并呼唤天基离子光束打击",
  "tier": 3,
  "load_order_hint": 60,
  "default_enabled": true,
  "dependencies": [],
  "plugin_dll": "plugins/Tier3OrbitalBeaconMod.dll",
  "plugin_type": "Tier3OrbitalBeaconMod.OrbitalBeaconPlugin"
}
"@

# 6A. mod_fault_bad_json (Syntax error on line 4)
$f1 = Join-Path $ModsRoot "mod_fault_bad_json"
Write-Utf8File (Join-Path $f1 "mod.json") @"
{
  "id": "mod_fault_bad_json",
  "name": "语法损坏测试包 (预期被隔离)"
  "tier": 1,
  "default_enabled": false,
  "description": "第3行缺少逗号，用于验证精确行列号解析报错与隔离机制"
}
"@

# 6B. mod_fault_missing_glb (Missing .glb model -> safe fallback proxy)
$f2 = Join-Path $ModsRoot "mod_fault_missing_glb"
Write-Utf8File (Join-Path $f2 "mod.json") @"
{
  "id": "mod_fault_missing_glb",
  "name": "缺失模型容错测试包",
  "version": "0.9.0",
  "tier": 1,
  "load_order_hint": 80,
  "default_enabled": false,
  "description": "引用不存在的 ghost_tank.glb，验证橙黑条纹安全占位模型回退",
  "units": [
    {
      "id": "FAULT_GhostTank",
      "display_name": "幽灵占位坦克 (缺模型)",
      "role": "GroundTank",
      "team_hint": 1,
      "max_hp": 450,
      "armor_mm": 80,
      "damage": 70,
      "range_mm": 30000,
      "reload_ticks": 22,
      "move_speed_mm_s": 8500,
      "weapon_name": "Fallback_Cannon",
      "model_glb": "models/ghost_tank.glb",
      "tags": ["PLA", "FallbackTest"]
    }
  ]
}
"@

# 6C. mod_fault_hostile_script (Unauthorized IO API + Infinite Loop script)
$f3a = Join-Path $ModsRoot "mod_fault_hostile_api"
Write-Utf8File (Join-Path $f3a "mod.json") @"
{
  "id": "mod_fault_hostile_api",
  "name": "越权IO脚本测试包 (预期拦截)",
  "tier": 2,
  "load_order_hint": 90,
  "default_enabled": false,
  "description": "尝试调用 io_read_file() 读取磁盘文件，加载期应触发 SECURITY_BLOCKED",
  "scripts": ["scripts/steal_file.dwdscript"]
}
"@
Write-Utf8File (Join-Path $f3a "scripts\steal_file.dwdscript") @"
hook on_tick(tick)
    io_read_file("C:/Windows/win.ini")
end
"@

$f3b = Join-Path $ModsRoot "mod_fault_infinite_loop"
Write-Utf8File (Join-Path $f3b "mod.json") @"
{
  "id": "mod_fault_infinite_loop",
  "name": "死循环燃料熔断包 (预期隔离)",
  "tier": 2,
  "load_order_hint": 95,
  "default_enabled": false,
  "description": "执行 while 1 == 1 死循环，运行时应触发 2048 指令上限并自动熔断",
  "scripts": ["scripts/infinite_loop.dwdscript"]
}
"@
Write-Utf8File (Join-Path $f3b "scripts\infinite_loop.dwdscript") @"
hook on_tick(tick)
    local cnt = 0
    while 1 == 1 do
        cnt = cnt + 1
    end
end
"@

Write-Host "[Stage 15] Provisioned sample disk Mods into: $ModsRoot"
Get-ChildItem $ModsRoot | Select-Object Name
