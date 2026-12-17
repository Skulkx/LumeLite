<#
.SYNOPSIS
    Generates four sample log files, each in a different format, for manual testing.

.DESCRIPTION
    The first three deliberately use three different parsers (Universal Text, CMTrace,
    JSON Lines) and cover the same time window, so merging them exercises the parts that
    only show up with mixed sources: cross-file ordering, the per-source colour marker and
    timeline correlation.

    They share one narrative: a backend degrades around the 90-minute mark and all three
    components react to it within the same few minutes. That gives the timeline something
    worth zooming into rather than uniform noise.

    The fourth is an Android logcat dump in its own four-hour window. It exists because the
    real device dump is a poor demonstration piece: it spans seven months but crams its
    221.953 lines into two six-minute clusters, so the timeline collapses to a sliver and the
    battery curves — 106 points — are barely visible. This one fills its four hours evenly,
    carries 480 battery samples with a discharge/load/charge story, and triggers exactly one
    finding in each of the six analysis packages.

    Timestamps are written in the local time zone of the machine that runs this, each in
    its format's own convention (bare wall clock / CMTrace bias / UTC with Z), so the
    three line up wherever they are generated.

    Deterministic: fixed seed, so re-running produces byte-identical files.

.PARAMETER OutputDirectory
    Where to write the logs. Defaults to this script's own folder.

.PARAMETER TargetBytes
    Approximate size per file. Default 2 MB.
#>
[CmdletBinding()]
param(
    [string]$OutputDirectory,
    [int]$TargetBytes = 2MB
)

$ErrorActionPreference = 'Stop'

# Resolved here rather than as a parameter default: $PSScriptRoot is not reliably bound
# inside param() when the script is invoked with -File.
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Path }
}
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null

# Anchor at 08:00 local on a fixed date so the files never drift between runs.
$start = [datetime]::new(2026, 8, 3, 8, 0, 0, [System.DateTimeKind]::Local)

# Windows TIME_ZONE_INFORMATION.Bias, which CMTrace writes: UTC = local + Bias.
# That is the negation of the colloquial offset - see Core/Parsers/CmTraceTimestamp.cs.
$biasMinutes = [int](-[System.TimeZoneInfo]::Local.GetUtcOffset($start).TotalMinutes)
$biasField   = '{0}{1:D3}' -f $(if ($biasMinutes -lt 0) { '-' } else { '+' }), [math]::Abs($biasMinutes)

# The shared incident: every file degrades inside this window.
$incidentFrom = $start.AddMinutes(90)
$incidentTo   = $start.AddMinutes(95)

function Test-InIncident([datetime]$t) { $t -ge $incidentFrom -and $t -lt $incidentTo }

# ── 1. Universal Text ────────────────────────────────────────────────────────
# 2026-08-03 08:00:00.123 [Worker] INFO Processed batch 17 in 42ms
function New-UniversalLog {
    $rng = [System.Random]::new(1001)
    $sb  = [System.Text.StringBuilder]::new()
    $t   = $start
    $i   = 0

    while ($sb.Length -lt $TargetBytes) {
        $t = $t.AddMilliseconds($rng.Next(150, 1200))
        $hot = Test-InIncident $t

        $level = if ($hot -and $rng.Next(3) -lt 2) { 'ERROR' }
                 elseif ($rng.Next(100) -lt 2)     { 'ERROR' }
                 elseif ($rng.Next(100) -lt 7)     { 'WARN'  }
                 elseif ($rng.Next(100) -lt 22)    { 'DEBUG' }
                 else                              { 'INFO'  }

        $msg = switch ($level) {
            'ERROR' { "Connection to backend refused after $($rng.Next(1,9)) retries" }
            'WARN'  { "Queue depth $($rng.Next(80,400)) above soft limit" }
            'DEBUG' { "cache lookup key=$($rng.Next(1000,9999)) hit" }
            default { "Processed batch $i in $($rng.Next(3,90))ms" }
        }

        [void]$sb.AppendLine("$($t.ToString('yyyy-MM-dd HH:mm:ss.fff')) [Worker] $level $msg")
        $i++
    }
    return $sb.ToString()
}

# ── 2. CMTrace / ConfigMgr ───────────────────────────────────────────────────
# <![LOG[msg]LOG]!><time="08:00:00.123-120" date="08-03-2026" component="CcmExec" ...>
function New-CmTraceLog {
    $rng = [System.Random]::new(2002)
    $sb  = [System.Text.StringBuilder]::new()
    $t   = $start
    $components = @('CcmExec', 'PolicyAgent', 'UpdatesDeploymentAgent', 'ContentTransferManager')

    while ($sb.Length -lt $TargetBytes) {
        $t = $t.AddMilliseconds($rng.Next(200, 2400))
        $hot = Test-InIncident $t

        # CMTrace type: 1 = Info, 2 = Warning, 3 = Error
        $type = if ($hot -and $rng.Next(3) -lt 2) { 3 }
                elseif ($rng.Next(100) -lt 2)     { 3 }
                elseif ($rng.Next(100) -lt 9)     { 2 }
                else                              { 1 }

        $msg = switch ($type) {
            3 { "Failed to download policy assignment - error 0x8007000$($rng.Next(1,9))" }
            2 { "Retrying request, attempt $($rng.Next(2,5)) of 5" }
            default { "Evaluating policy $([guid]::new(($rng.Next(1,9999)).ToString('D32'))) - state compliant" }
        }

        $comp   = $components[$rng.Next($components.Length)]
        $thread = $rng.Next(1000, 9999)

        [void]$sb.AppendLine(
            ('<![LOG[{0}]LOG]!><time="{1}{2}" date="{3}" component="{4}" context="" type="{5}" thread="{6}" file="execmgr.cpp:{7}">' -f
             $msg, $t.ToString('HH:mm:ss.fff'), $biasField, $t.ToString('MM-dd-yyyy'), $comp, $type, $thread, $rng.Next(100, 3000)))
    }
    return $sb.ToString()
}

# ── 3. JSON Lines (Serilog shape) ────────────────────────────────────────────
# {"@t":"2026-08-03T06:00:00.1230000Z","@l":"Information","@m":"..."}
function New-JsonLinesLog {
    $rng = [System.Random]::new(3003)
    $sb  = [System.Text.StringBuilder]::new()
    $t   = $start

    while ($sb.Length -lt $TargetBytes) {
        $t = $t.AddMilliseconds($rng.Next(180, 1500))
        $hot = Test-InIncident $t

        $level = if ($hot -and $rng.Next(3) -lt 2) { 'Error' }
                 elseif ($rng.Next(100) -lt 2)     { 'Error' }
                 elseif ($rng.Next(100) -lt 8)     { 'Warning' }
                 elseif ($rng.Next(100) -lt 20)    { 'Debug' }
                 else                              { 'Information' }

        $msg = switch ($level) {
            'Error'   { "Scheduled job failed: timeout after $($rng.Next(30,120))s" }
            'Warning' { "Worker pool saturated, $($rng.Next(1,40)) tasks queued" }
            'Debug'   { "Heartbeat ok, uptime $($rng.Next(1,9000))s" }
            default   { "Job $($rng.Next(1000,9999)) completed in $($rng.Next(10,900))ms" }
        }

        # @t is UTC with a Z suffix, which is this format's own convention.
        $obj = [ordered]@{
            '@t'      = $t.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ss.fffffffZ')
            '@l'      = $level
            '@m'      = $msg
            'Component' = 'Scheduler'
            'MachineName' = 'BUILD-AGENT-07'
        }
        [void]$sb.AppendLine(($obj | ConvertTo-Json -Compress))
    }
    return $sb.ToString()
}

# ── 4. Android Logcat (threadtime) ───────────────────────────────────────────
# 08-03 08:00:00.123  1341  1662 I ActivityManager: Displayed com.x/.Main: +237ms
#
# Anders als die drei oberen deckt dieser Dump ein eigenes Zeitfenster ab: vier Stunden
# gleichmaessig gefuellt, damit die Zeitachse nicht zu einem Strich zusammenfaellt. Der
# echte Referenzdump (samples/real-S20fe-logcat.log, nicht eingecheckt) taugt dafuer nicht —
# er spannt sieben Monate, hat seine 221.953 Zeilen aber in zwei Sechs-Minuten-Nestern.
#
# Der Akku erzaehlt eine Geschichte, damit die Kurven eine Form haben:
#   0-100 min   Entladen unter Last     92 -> 61 %, -600..-1200 mA, 28 -> 41 °C
#   100-130 min Lastspitze              schneller runter, Spitze 46 °C, Spannungseinbruch
#   130-240 min Laden                   61 -> 100 %, +1500 -> +250 mA, zurueck auf 33 °C
#
# Dazu je ein Ausloeser fuer jedes der sechs Analysepakete, damit das Panel etwas zeigt.
# Alle Werte sind erfunden — die Datei ist ein Anschauungsstueck, kein Geraetebefund.
function New-LogcatLog {
    $rng = [System.Random]::new(4004)
    $sb  = [System.Text.StringBuilder]::new()

    $durationMinutes = 240
    $batteryEverySec = 30

    # Zeilenabstand aus der Zielgroesse ableiten, damit die vier Stunden bei jeder Groesse
    # gleichmaessig gefuellt bleiben statt am Anfang zu verklumpen.
    $avgLineBytes  = 108
    $estimatedRows = [math]::Max(600, [int]($TargetBytes / $avgLineBytes))
    $stepMs        = [math]::Max(20, [int](($durationMinutes * 60000) / $estimatedRows))

    $t0 = [datetime]::new(2026, 8, 3, 8, 0, 0, [System.DateTimeKind]::Local)
    $t  = $t0

    function Fmt([datetime]$ts, [int]$processId, [int]$threadId, [string]$lvl, [string]$tag, [string]$msg) {
        '{0} {1,5} {2,5} {3} {4}: {5}' -f $ts.ToString('MM-dd HH:mm:ss.fff'), $processId, $threadId, $lvl, $tag, $msg
    }

    # Alltagsrauschen: Tag, Level, PID, Meldungsvorlage.
    $chatter = @(
        @(1341, 'I', 'ActivityManager',      'Killing background process com.example.svc{0} to reclaim memory'),
        @(1341, 'I', 'WindowManager',        'Relayout window {0} finished, frame changed'),
        @(1341, 'D', 'PowerManagerService',  'Screen state cached {0}, wakefulness awake'),
        @(1341, 'V', 'ActivityTaskManager',  'Resumed activity com.example/.Screen{0}'),
        @( 900, 'I', 'SurfaceFlinger',       'Frame {0} composited in HWC'),
        @( 900, 'D', 'SensorService',        'Sensor batch flushed, {0} events'),
        @(2400, 'I', 'Finsky',               'Sync task {0} completed, no updates pending'),
        @(2400, 'D', 'NetworkScheduler.Stats','Task com.android.vending/{0} started execution'),
        @(3120, 'I', 'ConnectivityService',  'Network capabilities updated for netId {0}'),
        @(3120, 'V', 'chatty',               'uid=1000 expire {0} lines'),
        @(4870, 'D', 'InputDispatcher',      'Dispatch motion event, seq {0}'),
        @(4870, 'I', 'PackageManager',       'Verification of package slice {0} succeeded')
    )

    # Einmalige Ereignisse, jeweils bei Minute X nach Start. Genau ein Ausloeser je Signal,
    # damit die Befundkarten realistische statt aufgeblasener Zahlen zeigen.
    $events = @(
        @(  3.0, 1341, 1662, 'I', 'ActivityTaskManager', 'Displayed com.example/.MainActivity: +412ms'),
        @(  7.5, 5210, 5210, 'I', 'art',                 'GC freed 184213(9MB) AllocSpace objects, 42(1MB) LOS objects'),
        @( 12.0, 5210, 5232, 'I', 'Choreographer',       'Skipped 37 frames!  The application may be doing too much work on its main thread.'),
        @( 18.0, 1341, 1664, 'W', 'ActivityManager',     'Slow operation: 512ms so far, now at startProcess: returned from zygote'),
        @( 24.0, 5210, 5210, 'D', 'StrictMode',          'StrictMode policy violation; ~duration=138 ms: android.os.StrictMode$StrictModeDiskReadViolation'),
        @( 31.0, 1341, 1662, 'W', 'ActivityManager',     'Permission Denial: opening provider com.example.data.Provider from ProcessRecord{ab12cd 7781:com.other/u0a221}'),
        @( 33.0, 7781, 7781, 'E', 'AppFramework',        'java.lang.SecurityException: Permission denied for content://com.example.data'),
        @( 39.0, 1180, 1180, 'I', 'bt_stack',            'btm_acl_created: peer BD_ADDR AA:BB:CC:DD:EE:FF, transport 1'),
        @( 40.0, 1180, 1191, 'I', 'BtGatt',              'onClientConnected() - clientIf=6, connected=true'),
        @( 41.0, 1341, 1662, 'I', 'BluetoothAdapter',    'onBluetoothStateChange: up=true'),
        @( 52.0, 1341, 1701, 'I', 'WifiService',         'setWifiEnabled: true, package=com.android.settings'),
        @( 53.0, 1052, 1052, 'I', 'wpa_supplicant',      'wlan0: CTRL-EVENT-CONNECTED - Connection to aa:bb:cc:dd:ee:ff completed'),
        @( 64.0, 5210, 5232, 'D', 'ExampleApp',          'onTrimMemory level 60, releasing bitmap cache'),
        @( 71.0, 1341, 1908, 'I', 'ActivityManager',     'Process com.example.worker (pid 6620) has died: cch  CEM '),
        @( 88.0, 1341, 1664, 'W', 'ActivityManager',     'Slow dispatch took 284ms main h=android.os.Handler'),

        # Lastspitze ab Minute 100: hier haeufen sich Ruckler, Hitze und ein Absturz.
        @(101.0, 5210, 5232, 'I', 'Choreographer',       'Skipped 149 frames!  The application may be doing too much work on its main thread.'),
        @(104.0,  627,  627, 'I', 'lmkd',                "Killing 'com.example.background' (6781), uid 10221, oom_score_adj 906 to free 71232kB"),
        @(106.0, 5210, 5210, 'E', 'AndroidRuntime',      'FATAL EXCEPTION: main'),
        @(106.1, 5210, 5210, 'E', 'AndroidRuntime',      'Process: com.example, PID: 5210'),
        @(106.2, 5210, 5210, 'E', 'AndroidRuntime',      'java.lang.IllegalStateException: Fragment already added'),
        @(112.0, 1341, 1341, 'E', 'ActivityManager',     'ANR in com.example (com.example/.MainActivity)'),
        @(112.1, 1341, 1341, 'E', 'ActivityManager',     'Reason: Input dispatching timed out (Application does not respond)'),
        @(118.0,  940,  940, 'F', 'DEBUG',               'signal 11 (SIGSEGV), code 1 (SEGV_MAPERR), fault addr 0x0000000000000018'),
        @(119.0, 1200, 1200, 'I', 'tombstoned',          'received crash request for pid 940'),
        @(124.0, 1341, 1341, 'W', 'Watchdog',            '*** WATCHDOG KILLING SYSTEM PROCESS: Blocked in handler on ActivityManager (ActivityManager)'),
        @(127.0,  500,  500, 'E', 'kernel',              'EXT4-fs error (device sda12): ext4_find_entry:1455: inode #2: comm installd: reading directory lblock 0'),
        @(129.0,  300,  300, 'E', 'Adreno-GSL',          'GPU HANG: e flags 0, ib 0x0 000000, ib1 0x00000000'),

        # Danach beruhigt sich das Geraet wieder.
        @(150.0, 1341, 1664, 'W', 'ActivityManager',     'Slow delivery took 331ms Broadcast'),
        @(178.0, 5210, 5210, 'I', 'art',                 'GC freed 92110(4MB) AllocSpace objects, 11(512KB) LOS objects'),
        @(205.0, 1341, 1662, 'I', 'ActivityTaskManager', 'Displayed com.example/.SettingsActivity: +198ms')
    )

    # Akkuverlauf: Prozent, Strom, Temperatur in Zehntelgrad, Spannung, Ladezustand.
    function Get-BatteryState([double]$minutes) {
        if ($minutes -lt 100) {
            $f = $minutes / 100.0
            return @{ Level = [int](92 - 31 * $f); Current = -600 - [int](600 * $f)
                      Temp = [int](280 + 130 * $f); Voltage = [int](4100 - 350 * $f)
                      Status = 3; Health = 2 }
        }
        if ($minutes -lt 130) {
            $f = ($minutes - 100) / 30.0
            return @{ Level = [int](61 - 9 * $f); Current = -1400 - [int](500 * $f)
                      Temp = [int](410 + 60 * $f); Voltage = [int](3750 - 150 * $f)
                      Status = 3; Health = 3 }   # 3 = OVERHEAT
        }
        $f = ($minutes - 130) / 110.0
        return @{ Level = [int](52 + 48 * $f); Current = 1500 - [int](1250 * $f)
                  Temp = [int](470 - 140 * $f); Voltage = [int](3600 + 750 * $f)
                  Status = 2; Health = 2 }       # 2 = CHARGING / GOOD
    }

    [void]$sb.AppendLine('--------- beginning of main')

    $nextBattery = 0.0
    $nextEvent   = 0
    $replayDone  = $false
    $row         = 0

    while ($t -lt $t0.AddMinutes($durationMinutes)) {
        $elapsed = ($t - $t0).TotalMinutes

        # Faellige Einmal-Ereignisse einschieben.
        while ($nextEvent -lt $events.Count -and $events[$nextEvent][0] -le $elapsed) {
            $e = $events[$nextEvent]
            [void]$sb.AppendLine((Fmt $t $e[1] $e[2] $e[3] $e[4] $e[5]))
            $nextEvent++
        }

        # Akkuzeile alle 30 s — 480 Messpunkte ueber vier Stunden.
        if (($t - $t0).TotalSeconds -ge $nextBattery) {
            $b = Get-BatteryState $elapsed
            $msg = ('Sending ACTION_BATTERY_CHANGED: level:{0}, scale:100, status:{1}, health:{2}, ' +
                    'present:true, voltage:{3}, temperature:{4}, technology:Li-ion, ' +
                    'current_avg:{5}, current_now:{6}, charge_counter:{7}') -f
                   $b.Level, $b.Status, $b.Health, $b.Voltage, $b.Temp, $b.Current, $b.Current, (3042934 + $row)
            [void]$sb.AppendLine((Fmt $t 1341 1660 'D' 'BatteryService' $msg))
            $nextBattery += $batteryEverySec
        }

        # Puffergrenze mit Rueckwaertssprung: der zweite Ringpuffer setzt drei Minuten
        # frueher ein. Genau so entsteht der Sprung, den LogProfileAnalyzer meldet.
        if (-not $replayDone -and $elapsed -ge 132) {
            $replayDone = $true
            $resume = $t
            [void]$sb.AppendLine('--------- beginning of system')
            $rt = $t.AddMinutes(-3)
            for ($k = 0; $k -lt 40; $k++) {
                [void]$sb.AppendLine((Fmt $rt 1341 1341 'I' 'SystemServer' "Service com.android.server.Slice$k started"))
                $rt = $rt.AddSeconds(4.5)
            }
            $t = $resume
        }

        $c   = $chatter[$rng.Next($chatter.Count)]
        $lvl = if ($rng.Next(100) -lt 4) { 'W' } elseif ($rng.Next(100) -lt 2) { 'E' } else { $c[1] }
        [void]$sb.AppendLine((Fmt $t $c[0] ($c[0] + $rng.Next(1, 400)) $lvl $c[2] ($c[3] -f $rng.Next(10, 99999))))

        $t = $t.AddMilliseconds($stepMs + $rng.Next(-8, 9))
        $row++
    }

    # Akkugesundheit: Samsungs Absolute State of Charge, gegen Ende einmal geschrieben.
    [void]$sb.AppendLine((Fmt $t 1341 1341 'D' 'BatteryService' '!@[BatteryInfo] readFromFile /sys/class/power_supply/battery/fg_asoc: 87'))
    [void]$sb.AppendLine((Fmt $t.AddMilliseconds(2) 1341 1341 'D' 'BatteryService' '!@[BatteryInfo] readFromFile /efs/FactoryApp/asoc: 86'))

    return $sb.ToString()
}

$utf8NoBom = [System.Text.UTF8Encoding]::new($false)

$files = @(
    @{ Name = 'sample-app-universal.log'; Content = (New-UniversalLog) }
    @{ Name = 'sample-ccmexec-cmtrace.log'; Content = (New-CmTraceLog) }
    @{ Name = 'sample-service-jsonlines.json'; Content = (New-JsonLinesLog) }
    @{ Name = 'sample-android-logcat.log'; Content = (New-LogcatLog) }
)

foreach ($f in $files) {
    $path = Join-Path $OutputDirectory $f.Name
    [System.IO.File]::WriteAllText($path, $f.Content, $utf8NoBom)
    $size = (Get-Item $path).Length
    '{0,-32} {1,8:N2} MB' -f $f.Name, ($size / 1MB)
}
