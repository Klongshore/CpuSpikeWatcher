namespace CpuSpikeWatcher.Core.Knowledge;

/// <summary>Plain-English notes on processes, services and drivers that often show up in CPU spikes.</summary>
public static class KnownCulprits
{
    private static readonly Dictionary<string, string> Processes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["System interrupts"] = "Not a program: time the CPU spends in drivers' interrupt and DPC code. The driver list below says which hardware is asking for attention.",
        ["System"] = "Windows' kernel and drivers' worker threads. The busy-thread list below names the driver each one belongs to.",
        ["Registry"] = "Windows' registry store. Busy when something reads or writes the registry heavily.",
        ["Memory Compression"] = "Windows compressing memory to avoid using the page file. Busy when RAM is nearly full.",
        ["Secure System"] = "Windows' virtualization-based security. Usually tiny; heavy use points to a security feature or driver.",
        ["MsMpEng"] = "Microsoft Defender Antivirus scanning. Often a scheduled or post-update scan, or scanning files another program is writing.",
        ["MpDefenderCoreService"] = "Microsoft Defender's core service. Busy during scans and definition updates.",
        ["NisSrv"] = "Microsoft Defender network inspection.",
        ["MsSense"] = "Microsoft Defender for Endpoint (a work-managed security agent).",
        ["SearchIndexer"] = "Windows Search building its index of your files. Usually runs when the PC has been idle.",
        ["SearchProtocolHost"] = "Windows Search reading files to index them.",
        ["SearchFilterHost"] = "Windows Search reading file contents to index them.",
        ["TiWorker"] = "Windows Modules Installer: installing or cleaning up Windows updates. Can run for a long time after Patch Tuesday.",
        ["TrustedInstaller"] = "Windows Modules Installer service: installs Windows updates and features.",
        ["MoUsoCoreWorker"] = "Windows Update checking for, downloading or preparing updates.",
        ["UsoClient"] = "Windows Update's scheduled scan.",
        ["CompatTelRunner"] = "Microsoft Compatibility Telemetry: scans installed programs and sends diagnostics. Runs on a schedule.",
        ["WmiPrvSE"] = "WMI provider host: answers other programs' questions about the system. Something else is asking; see the parent and the other busy programs.",
        ["dwm"] = "Desktop Window Manager: draws everything on screen. Busy with animations, many windows or a graphics driver problem.",
        ["audiodg"] = "Windows audio engine, including sound 'enhancements' from the audio driver.",
        ["explorer"] = "File Explorer, the taskbar and desktop. Busy when a folder or a shell extension is slow.",
        ["dllhost"] = "COM Surrogate: runs helpers such as thumbnail and media-file readers. A bad codec or thumbnail handler can keep it busy.",
        ["RuntimeBroker"] = "Checks permissions for Store apps. Busy when a Store app is busy.",
        ["backgroundTaskHost"] = "Runs a Store app's background task.",
        ["WUDFHost"] = "Hosts user-mode drivers (sensors, fingerprint readers, some USB devices).",
        ["svchost"] = "Hosts Windows services. The services listed below are the ones in this process.",
        ["OneDrive"] = "OneDrive syncing files.",
        ["msedgewebview2"] = "A web view used by another app (Widgets, Teams, Outlook and others). Its parent shows which app.",
        ["sihost"] = "Shell Infrastructure Host: notifications, Action Center and parts of the taskbar.",
        ["StartMenuExperienceHost"] = "The Start menu.",
        ["ShellExperienceHost"] = "Taskbar pop-ups such as the clock, volume and network panels.",
        ["SgrmBroker"] = "System Guard Runtime Monitor, part of Windows security.",
        ["smartscreen"] = "Microsoft Defender SmartScreen checking a downloaded file or app.",
        ["csrss"] = "Client/Server Runtime, a core Windows process. Heavy use is rare and usually means a driver or console problem.",
        ["lsass"] = "Sign-in and security. Busy with heavy authentication, for example many network connections or a stuck VPN client.",
        ["spoolsv"] = "Print spooler. A stuck print job or printer driver can keep it busy.",
        ["powershell"] = "A PowerShell script. The command line shows which one.",
        ["pwsh"] = "A PowerShell script. The command line shows which one.",
        ["conhost"] = "Console window host for a command-line program; its parent is the program doing the work.",
        ["NVDisplay.Container"] = "NVIDIA display driver helper.",
        ["RtkAudUService64"] = "Realtek audio driver helper.",
    };

    private static readonly Dictionary<string, string> Services = new(StringComparer.OrdinalIgnoreCase)
    {
        ["wuauserv"] = "Windows Update.",
        ["UsoSvc"] = "Windows Update orchestrator.",
        ["BITS"] = "Background download service (used by Windows Update and others).",
        ["DoSvc"] = "Delivery Optimization: shares Windows updates with other PCs.",
        ["WSearch"] = "Windows Search indexing.",
        ["DiagTrack"] = "Connected User Experiences and Telemetry: Windows diagnostics.",
        ["SysMain"] = "SysMain (Superfetch): preloads programs into memory.",
        ["Winmgmt"] = "WMI: answers other programs' questions about the system.",
        ["TrustedInstaller"] = "Installs Windows updates and features.",
        ["Dnscache"] = "DNS client: looks up web addresses.",
        ["DPS"] = "Diagnostic Policy Service: Windows troubleshooting.",
        ["WdiServiceHost"] = "Diagnostic service host.",
        ["WdiSystemHost"] = "Diagnostic system host.",
        ["Schedule"] = "Task Scheduler.",
        ["CryptSvc"] = "Cryptographic services: checks signatures, often during updates.",
        ["EventLog"] = "Windows Event Log. Busy when something writes a flood of events.",
        ["AppXSvc"] = "Installs and updates Store apps.",
        ["ClipSVC"] = "Store app licensing.",
        ["InstallService"] = "Microsoft Store install service.",
        ["StorSvc"] = "Storage service (Storage Sense and drive settings).",
        ["TabletInputService"] = "Touch keyboard and handwriting.",
        ["Themes"] = "Themes.",
        ["Audiosrv"] = "Windows Audio.",
        ["AudioEndpointBuilder"] = "Windows audio device manager.",
        ["WlanSvc"] = "Wi-Fi.",
        ["WpnService"] = "Push notifications.",
        ["CDPSvc"] = "Connected Devices Platform (phone link, nearby sharing).",
        ["PcaSvc"] = "Program Compatibility Assistant.",
        ["NcbService"] = "Network connection broker.",
        ["LanmanServer"] = "File and printer sharing.",
        ["iphlpsvc"] = "IP Helper (IPv6 transition technologies).",
        ["BFE"] = "Base Filtering Engine (Windows Firewall).",
        ["mpssvc"] = "Windows Firewall.",
        ["Spooler"] = "Print spooler.",
        ["TokenBroker"] = "Web account sign-in.",
        ["UserDataSvc"] = "User data access (contacts, calendar for apps).",
        ["Power"] = "Power management.",
    };

    // Matched by prefix so that versioned names (Netwtw14.sys, rt640x64.sys) are covered.
    private static readonly (string Prefix, string Note)[] Drivers =
    [
        ("ACPI", "ACPI: firmware power management (battery, thermal, lid, embedded controller). Constant ACPI interrupts often point to a BIOS/firmware or battery issue; a BIOS update or the laptop maker's chipset driver often fixes it."),
        ("ntoskrnl", "The Windows kernel itself, usually timers and power management. If it dominates, look at the next drivers down the list."),
        ("hal", "Hardware abstraction layer (timers, interrupt controller)."),
        ("intelppm", "Intel processor power management."),
        ("amdppm", "AMD processor power management."),
        ("Wdf01000", "Windows Driver Framework, used by many drivers: the real driver is one of its users. The device list helps; also check the next drivers down."),
        ("ndis", "Windows networking core (Wi-Fi and Ethernet). Look at the network adapter in the list; updating its driver often helps."),
        ("tcpip", "Windows TCP/IP networking: lots of network traffic or a network filter driver."),
        ("Netwtw", "Intel Wi-Fi driver. Updating it from Intel or the laptop maker is the usual fix."),
        ("Netwbw", "Intel Wi-Fi driver. Updating it from Intel or the laptop maker is the usual fix."),
        ("Netwlv", "Intel Wi-Fi driver. Updating it from Intel or the laptop maker is the usual fix."),
        ("rtwlane", "Realtek Wi-Fi driver."),
        ("rtwlanu", "Realtek USB Wi-Fi driver."),
        ("athw", "Qualcomm Atheros Wi-Fi driver."),
        ("Qcamain", "Qualcomm Atheros Wi-Fi driver."),
        ("mtkwl", "MediaTek Wi-Fi driver."),
        ("bcmwl", "Broadcom Wi-Fi driver."),
        ("rt640", "Realtek Ethernet driver."),
        ("rt68", "Realtek Ethernet driver."),
        ("e1d6", "Intel Ethernet driver."),
        ("storport", "Storage port driver (SSDs and disks). Heavy disk activity, or a storage driver problem."),
        ("stornvme", "Windows NVMe SSD driver: heavy disk activity."),
        ("storahci", "Windows SATA (AHCI) driver: heavy disk activity."),
        ("iaStor", "Intel Rapid Storage driver. Updating it, or the laptop maker's chipset driver, often helps."),
        ("USBXHCI", "USB 3 controller. A USB device (often a hub, dock, webcam or a failing device) is busy; try unplugging devices one at a time."),
        ("USBPORT", "USB controller. A USB device is busy; try unplugging devices one at a time."),
        ("usbccgp", "Composite USB device driver: one of the USB devices."),
        ("UcmUcsi", "USB-C connector manager: a USB-C charger, dock or cable."),
        ("nvlddmkm", "NVIDIA graphics driver. Updating or reinstalling the graphics driver often helps."),
        ("amdkmdag", "AMD graphics driver."),
        ("atikmdag", "AMD graphics driver."),
        ("igdkmd", "Intel graphics driver."),
        ("dxgkrnl", "Windows graphics kernel (DirectX): the graphics driver or display."),
        ("dxgmms", "Windows graphics memory manager: the graphics driver."),
        ("HDAudBus", "High Definition Audio bus: the sound hardware."),
        ("IntcAudioBus", "Intel Smart Sound audio."),
        ("RTKVHD", "Realtek audio driver."),
        ("portcls", "Windows audio port driver: sound playback or the audio driver."),
        ("ks", "Kernel streaming: audio or webcam streams."),
        ("iaLPSS", "Intel Serial IO (touchpad, sensors, I2C devices)."),
        ("i8042prt", "Built-in keyboard and PS/2 touchpad."),
        ("SynTP", "Synaptics touchpad driver."),
        ("ETD", "ELAN touchpad driver."),
        ("BTHUSB", "Bluetooth."),
        ("ibtusb", "Intel Bluetooth."),
        ("TeeDriver", "Intel Management Engine interface."),
        ("WdFilter", "Microsoft Defender's file filter: virus scanning of file activity."),
        ("fltmgr", "File system filter manager: antivirus or backup filter drivers watching file activity."),
        ("Ntfs", "NTFS file system: heavy file activity."),
        ("CLASSPNP", "Storage class driver: heavy disk activity."),
        ("volsnap", "Volume Shadow Copy: a backup or restore point."),
    ];

    public static string? ForProcess(string name)
    {
        var key = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        return Processes.GetValueOrDefault(key);
    }

    public static string? ForService(string serviceName) => Services.GetValueOrDefault(serviceName);

    public static string? ForDriver(string fileName)
    {
        var name = Path.GetFileName(fileName);
        foreach (var (prefix, note) in Drivers)
        {
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && (name.Length == prefix.Length || prefix.Length >= 4 || name[prefix.Length] == '.'))
            {
                return note;
            }
        }

        return null;
    }
}
