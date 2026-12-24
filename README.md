# CPU Spike Watcher

A Windows app that sits in the tray, watches the CPU all the time, and writes a detailed report whenever one
program uses more than 25% of the CPU for more than 5 seconds. When the busy "program" is **System
interrupts**, it traces Windows' interrupt activity and names the driver, and the device behind it, that is
using the time. It also logs CPU and GPU temperatures and fan speeds all the time, shows them before, during
and after each spike, and flags the fans speeding up or the PC running hot when no program is busy. Nothing
it records leaves your PC.

## Run it on Windows

This repo holds the source only, not ready-made exe files. Build one first (see [Build from source](#build-from-source)). There are two kinds:

| Build | Size | Needs |
| --- | --- | --- |
| Standalone | ~53 MB | Nothing. Just run it. |
| Small | ~9 MB | The free **.NET 10 Desktop Runtime (x64)** from Microsoft. Windows offers to download it the first time if it's missing. |

1. Copy the exe somewhere permanent, e.g. `C:\Tools\CpuSpikeWatcher\`.
2. Double-click it. Windows SmartScreen may say "Windows protected your PC" because the exe isn't
   code-signed; choose **More info → Run anyway**.
3. Click **Restart as administrator** at the top of the window (see below).
4. Open **Settings…** and tick **Start when I sign in to Windows**, so it's already watching the next time the fans start.
5. Closing the window keeps it running in the tray. Right-click the tray icon and choose **Exit** to stop it.

**Administrator or not?** Without administrator rights it still catches every busy program and logs who it
is in full. But Windows only lets an administrator see *which driver* is behind System interrupts, and some
details of other people's or system processes. So run it as administrator. If you tick **Start when I sign in to Windows**
while it runs as administrator, it adds a Task Scheduler entry that starts it as administrator at sign-in
without a prompt, keeps running on battery, and has no time limit. Without administrator rights, the same box
uses the normal per-user start-up list instead.

It was built and tested on Linux with automated tests of its logic, but it hasn't been run on Windows yet.
If something looks wrong, the log folder and the status bar at the bottom of the window are the first places
to look.

## What counts as a spike

- CPU is measured the way Task Manager measures it: as a share of the **whole PC** (all cores together),
  sampled every second.
- A spike starts when one program stays **above 25% for more than 5 seconds**. Dips under the line of up to 1
  second don't reset the clock, so a busy-but-jittery program still counts.
- **System interrupts** is treated as its own program, exactly like Task Manager's row of that name.
- A spike ends once the program has been back under the line for a short while. Each spike gets one report
  when it's confirmed, and an "ended" line with how long it lasted, its peak and its average.
- If the PC sleeps, any open spike is closed rather than stretched across the sleep.

## Heat and fans

Every 2 seconds the app reads the PC's temperature and fan sensors and keeps them alongside the CPU samples.

**What it can read depends on how it runs:**

| Running as | Reads |
| --- | --- |
| Not administrator | Only Windows' own thermal zone (a single board temperature, if the laptop reports one). No CPU temperature, GPU or fans. |
| Administrator | Also the GPU (NVIDIA, AMD and Intel, through their drivers), board and SuperIO sensors on desktops, and the battery. |
| Administrator with PawnIO installed | Also the CPU's own package and core temperatures and, on many PCs, fan speeds. |

**PawnIO** is a free, open-source driver that the sensor library ([LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor))
uses to read the CPU's temperature registers and the fan controller. The app **never installs it**. Installing a
driver is your choice; it comes from its own project at [pawnio.eu](https://pawnio.eu). Restart CPU Spike Watcher
after installing it.

Many laptops keep the fan speed inside the embedded controller where no Windows tool can read it, even with
PawnIO. When that happens the app says so in the window and spots fan ramp-ups from the temperature climbing
quickly instead, since that's what makes the fans start.

**Heat and fan events.** These are logged only when **no program was over the CPU limit** during them or in the minute
before, so they catch exactly the "fans start while the laptop is idle" case:

- **Fans sped up:** the fastest fan is at least **1,000 RPM** above its lowest speed in the minute before,
  for **5 seconds**.
- **Warmed up quickly:** the CPU (or GPU, or thermal zone) is at least **15 °C** warmer than its lowest
  in the minute before, for **5 seconds**. This is the stand-in when fan speed can't be read.
- **Running hot:** the CPU or GPU (or the thermal zone, when neither can be read) is at or above **85 °C**
  for **10 seconds**.

Each event's report gives the temperatures and fans in the minute before it, at the moment it was logged and at
its peak, plus the busiest programs (averaged from 5 seconds before it started), System interrupts, whether you
were using the PC, and battery or plugged in. A program that is busy but under the 25% line shows up here,
which is often the answer.

## The report for each spike

For an ordinary program (including `svchost.exe`, `System` and the like) the report gives:

- **File, description, company, product and version, and who signed it** (from its own signature or
  Windows' catalog), so you can tell a real Windows file from something pretending to be one.
- **Command line, when it started, who it runs as, and which program started it.**
- For `svchost.exe`, **which Windows services** live in that process, since that's what actually tells
  you what it's doing.
- For Store apps, the app package; for programs with a window, its title.
- **Its busiest threads** and which DLL or module each one started in, with the thread's name when it has one.
  This often points at the plug-in or part of the program that's busy.
- For the **System** process, the busiest kernel threads and the driver each belongs to.
- **At the time:** whether you were using the PC or it was idle (and for how long), battery or plugged in,
  the whole PC's CPU, and anything else that was busy.
- **Heat and fans:** the temperatures and fan speed in the 30 seconds before the spike, when it was logged,
  the peak during it, and the 30 seconds after it ended (added to the report once that time has passed).
- A short plain-English note when the program or service is a well-known cause (Defender scans, Windows
  Update, Search indexing, and so on).

For **System interrupts**, as administrator, the app traces 10 seconds of Windows' interrupt and deferred
procedure call (DPC) activity as soon as the spike begins, then lists the drivers that used the time:

```
Drivers while tracing (10 s; interrupts and DPCs used 41.2% of the whole PC's CPU):
  ACPI.sys            38.9%  (DPC 37.5%, ISR 1.4%; 51,203 DPCs, 51,330 ISRs; longest 412 µs)
      Microsoft ACPI Driver · version 10.0.26100.1 · service ACPI
      Devices: Microsoft ACPI-Compliant System
      File: C:\Windows\System32\drivers\ACPI.sys
```

That example is made up, but ACPI, Wi-Fi, Bluetooth, USB, graphics and audio drivers are the usual
causes. The report adds a note for the common ones. The fix is almost always a **driver, BIOS or firmware
update from the laptop maker's support site** (not just Windows Update), or turning off the device the
driver belongs to to confirm it.

## The window

- **Right now:** the whole PC's CPU and System interrupts over the last 10 minutes, with the 25% line drawn,
  and the busiest programs this second. Anything over the line is shown in red.
- **Spikes:** every spike logged, newest first. Click one to see its full report. **Copy report** copies it;
  **Never log this program** adds it to the ignore list (handy for a game or a video export you expect to be
  busy).
- **Heat & fans:** a chart of the last 20 minutes (CPU or thermal zone and GPU in °C, the fastest fan on the
  right-hand scale, and the 85 °C line), every sensor with its current, lowest and highest reading since the
  app started, and the list of heat and fan events with their reports. The line at the top says which sensors
  are being read and, plainly, which can't be and why.
- The current temperature and fan speed also show at the top of the window and in the tray icon's tooltip.
- A notification pops up for each spike; click it to jump to that report. **Pause notifications for 1 hour**
  is in the tray menu. Spikes are still logged while notifications are paused. Heat and fan events also notify,
at most once every 10 minutes.

## Settings

| Setting | Default |
| --- | --- |
| Spike threshold | 25% of the whole PC |
| How long it must last | 5 seconds |
| Allowed dip below the line | 1 second |
| Performance log every | 10 seconds |
| Keep logs for | 30 days |
| Trace drivers when System interrupts is busy | On (needs administrator) |
| How long to trace | 10 seconds |
| Show a notification for each spike | On |
| Read temperatures and fan speeds | On |
| Log running hot at or above | 85 °C (for 10 seconds) |
| Log warming up by at least | 15 °C within a minute (for 5 seconds) |
| Log fans speeding up by at least | 1,000 RPM (for 5 seconds) |
| Notify for fan and heat events with no busy program | On |
| Start when I sign in to Windows | Off until you tick it |
| Never log these programs | Empty |

## Where your data lives

Everything is in `%LOCALAPPDATA%\CpuSpikeWatcher\` (**Open log folder** opens it):

- `settings.json` – your settings.
- `logs\spikes.txt` – the readable reports, one after another. Rolled to `spikes-old.txt` past 20 MB.
- `logs\spikes.jsonl` – the same reports as one JSON object per line, for scripts or spreadsheets.
- `logs\heat.txt` and `logs\heat.jsonl` – the heat and fan events, readable and as JSON. `heat.txt` is
  rolled to `heat-old.txt` past 20 MB.
- `logs\perf-yyyy-MM-dd.csv` – one row every 10 seconds all day: average and peak CPU, System interrupts,
  DPCs, the highest CPU and GPU temperature, the hottest sensor, the fastest fan, and the busiest program, so
  you can see what the PC was doing even when nothing crossed the line. A cell is empty when that sensor
  can't be read. If today's file was started by the earlier version (without the heat columns), it's moved
  aside to `perf-yyyy-MM-dd-earlier.csv` and a new one starts.

Times are your PC's local time, written as `yyyy-MM-dd HH:mm:ss`. Logs older than 30 days are deleted.

## Build from source

Needs the .NET 10 SDK. From the root of this repo:

```
dotnet test tests/CpuSpikeWatcher.Core.Tests
dotnet publish src/CpuSpikeWatcher.App -c Release -r win-x64 -p:SelfContained=false -p:PublishSingleFile=true -p:DebugType=none
```

Add `-p:SelfContained=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true`
for the standalone build.

### Layout

- `src/CpuSpikeWatcher.Core` – everything that can be tested without Windows: reading Windows' process and
  processor tables, the CPU maths, spike detection, adding up driver time from interrupt events, reports,
  logs and settings.
- `src/CpuSpikeWatcher.App` – the Windows parts: the window and tray icon, the calls into Windows that read
  processes, signatures, services, drivers and devices, the kernel event trace (via Microsoft's
  TraceEvent library), and the temperature and fan sensors (via LibreHardwareMonitorLib, MPL-2.0, with
  Windows' thermal zones as the fallback).
- `tests/CpuSpikeWatcher.Core.Tests` – MSTest and Moq tests for the core (405 tests).
