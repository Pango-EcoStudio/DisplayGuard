using System;
using System.IO;
using System.Diagnostics;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class Native
{
    internal delegate bool MonitorCallback(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);
    [DllImport("user32.dll")] internal static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorCallback callback, IntPtr data);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] internal static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("dxva2.dll")] internal static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr h, out uint count);
    [DllImport("dxva2.dll", CharSet=CharSet.Unicode)] internal static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr h, uint count, [Out] PhysicalMonitor[] monitors);
    [DllImport("dxva2.dll")] internal static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr h, byte code, out int type, out uint value, out uint maximum);
    [DllImport("dxva2.dll")] internal static extern bool DestroyPhysicalMonitors(uint count, [In] PhysicalMonitor[] monitors);
    [DllImport("user32.dll")] internal static extern int GetSystemMetrics(int index);
    [StructLayout(LayoutKind.Sequential)]
    internal struct LastInputInfo
    {
        internal uint size;
        internal uint tick;
    }
    [DllImport("user32.dll")]
    static extern bool GetLastInputInfo(ref LastInputInfo info);
    internal static uint LastInputTick()
    {
        var info=new LastInputInfo { size=(uint)Marshal.SizeOf(typeof(LastInputInfo)) };
        return GetLastInputInfo(ref info)?info.tick:0;
    }
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    internal struct MonitorInfo
    {
        internal int size, left, top, right, bottom, workLeft, workTop, workRight, workBottom, flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=32)] internal string device;
    }
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    internal struct PhysicalMonitor
    {
        internal IntPtr handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=128)] internal string description;
    }
    [DllImport("dxva2.dll")] static extern bool SetVCPFeature(IntPtr monitor, byte code, uint value);
    internal static string Read(uint powerCommand, out string commandResult, out int commandAccepted)
    {
        var lines=new StringBuilder();
        lines.AppendLine("检查时间 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        bool remote=GetSystemMetrics(0x1000)!=0;
        lines.AppendLine(remote?"当前为远程桌面会话，列出的可能是虚拟显示器。":"当前为本机桌面会话，显示器名称与实际设备可能不完全一致。");
        lines.AppendLine();
        int seen=0, accepted=0, attempted=0;
        MonitorCallback callback=delegate(IntPtr h, IntPtr dc, IntPtr rect, IntPtr data) {
            seen++;
            var info=new MonitorInfo();
            info.size=Marshal.SizeOf(info);
            if(!GetMonitorInfo(h,ref info)) { lines.AppendLine("显示器 "+seen+"  信息读取失败"); return true; }
            lines.AppendLine("显示器 "+seen+"  "+info.device+(info.flags==1?"（主显示器）":""));
            lines.AppendLine("系统状态  已加入当前桌面，"+(info.right-info.left)+" × "+(info.bottom-info.top));
            uint count;
            // A remote desktop session can make the reported display virtual, but
            // do not skip the physical-monitor enumeration before a user-requested
            // power command. If the session exposes no physical monitor, the
            // command will simply report 0 accepted devices below.
            if(!GetNumberOfPhysicalMonitorsFromHMONITOR(h,out count) || count==0 || count>32)
            { lines.AppendLine("实体屏电源状态  无法确定"); lines.AppendLine(); return true; }
            var list=new PhysicalMonitor[count];
            if(!GetPhysicalMonitorsFromHMONITOR(h,count,list))
            { lines.AppendLine("实体屏电源状态  无法确定"); lines.AppendLine(); return true; }
            try
            {
                foreach(var p in list)
                {
                    bool sentPowerCommand=false;
                    if(powerCommand!=0)
                    {
                        attempted++;
                        sentPowerCommand=SetVCPFeature(p.handle,0xD6,powerCommand);
                        if(sentPowerCommand) accepted++;
                    }
                    string result="无法确定";
                    // Reading D6 immediately after sending the power-off command can
                    // wake up some displays. Do not query it again on the off path.
                    // The tray state is updated from the command result and polling is
                    // suspended until the user explicitly checks or turns the display on.
                    if(powerCommand==4)
                    {
                        result=sentPowerCommand?"已发送关闭指令，暂不回读状态":"关闭指令发送失败，暂不回读状态";
                    }
                    else
                    {
                        int type; uint value, max;
                        if(GetVCPFeatureAndVCPFeatureReply(p.handle,0xD6,out type,out value,out max))
                        {
                            switch(value)
                            {
                                case 1: result="显示器报告已开启"; break;
                                case 2: result="显示器报告待机"; break;
                                case 3: result="显示器报告休眠"; break;
                                case 4: result="显示器报告关闭"; break;
                                case 5: result="显示器报告硬关闭"; break;
                                default: result="显示器返回状态代码 "+value+"，无法判断"; break;
                            }
                        }
                    }
                    lines.AppendLine("设备  "+(String.IsNullOrWhiteSpace(p.description)?"名称未知":p.description));
                    lines.AppendLine("实体屏电源状态  "+result);
                }
            }
            finally { DestroyPhysicalMonitors(count,list); }
            lines.AppendLine();
            return true;
        };
        if(!EnumDisplayMonitors(IntPtr.Zero,IntPtr.Zero,callback,IntPtr.Zero)) lines.AppendLine("显示器枚举失败。");
        if(seen==0) lines.AppendLine("未检测到当前桌面显示器。");
        lines.AppendLine("注意：显示器报告可能不准确。系统识别到屏幕、显示器报告开启，都不能证明现场有人或画面可见。");
        lines.AppendLine("检测不会打开或关闭屏幕。不支持电源查询时显示“无法确定”。");
        commandAccepted=accepted;
        commandResult=powerCommand==0?"":attempted==0?"未找到可控制的物理显示器。":
            (powerCommand==1?"开启":"关闭")+"指令已发送成功 "+accepted+" / "+attempted+" 台。请以实际状态为准。";
        return lines.ToString();
    }
}

internal sealed class Incoming
{
    readonly string path;
    long cursor;
    DateTime birth;
    bool attached;
    string partial="";
    // Only correlate desktop-session events observed in this Windows session.
    // This is a best-effort signal, never proof that the machine is locked.
    readonly string desktop="D"+Process.GetCurrentProcess().SessionId;
    readonly HashSet<long> live=new HashSet<long>();
    long? candidate;
    readonly Stopwatch candidateAge=new Stopwatch();
    readonly Stopwatch unpaired=new Stopwatch();
    internal bool Connected { get { return live.Count>0 || (unpaired.IsRunning && unpaired.ElapsedMilliseconds<90000); } }
    internal bool LastEnded { get; private set; }
    static bool SessionNumber(string line,out long id)
    {
        const string key="tvsessionprotocol::TVSessionID = ";
        int pos=line.IndexOf(key,StringComparison.Ordinal);
        id=0;
        if(pos<0) return false;
        int begin=pos+key.Length, end=begin;
        if(end<line.Length && line[end]=='-') end++;
        while(end<line.Length && Char.IsDigit(line[end])) end++;
        return Int64.TryParse(line.Substring(begin,end-begin),out id);
    }
    internal bool Observe(string line)
    {
        if(line.IndexOf("SessionManagerDesktop::",StringComparison.OrdinalIgnoreCase)<0) return false;
        var parts=line.Split(new[]{' ','\t'},6,StringSplitOptions.RemoveEmptyEntries);
        if(parts.Length>=6 && parts[4].StartsWith("D") && parts[4].TrimEnd('!')!=desktop) return false;
        long id;
        if(line.Contains("SessionManagerDesktop::InitiateDesktopSession: creating session"))
        {
            candidate=SessionNumber(line,out id)?(long?)id:null;
            candidateAge.Restart();
        }
        else if(IsStart(line))
        {
            bool fresh=true;
            if(candidate.HasValue && candidateAge.ElapsedMilliseconds<30000)
                fresh=live.Add(candidate.Value);
            else unpaired.Restart();
            candidate=null;
            LastEnded=false;
            return fresh;
        }
        else if(line.Contains("SessionManagerDesktop::SessionTerminate: removing session") && SessionNumber(line,out id))
        {
            if(candidate==id) candidate=null;
            if(live.Remove(id) && live.Count==0) LastEnded=true;
        }
        else if(line.Contains("SessionManagerDesktop::ShutDown: SHUTDOWN start"))
        {
            if(live.Count>0) LastEnded=true;
            live.Clear();
            unpaired.Reset();
            candidate=null;
        }
        return false;
    }
    internal bool Available { get; private set; }
    internal static string Find()
    {
        string fallback=null;
        foreach(string key in new[]{"ProgramW6432","ProgramFiles","ProgramFiles(x86)"})
        {
            var dir=Environment.GetEnvironmentVariable(key);
            if(String.IsNullOrEmpty(dir)) continue;
            var file=Path.Combine(dir,"TeamViewer","TeamViewer15_Logfile.log");
            if(File.Exists(file)) return file;
            if(fallback==null) fallback=file;
        }
        return fallback;
    }
    internal Incoming(string file) { path=file; Poll(); }
    internal static bool IsStart(string line)
    {
        return line.IndexOf("SessionManagerDesktop::ReportSession(): report incoming session",StringComparison.OrdinalIgnoreCase)>=0;
    }
    internal bool Poll()
    {
        LastEnded=false;
        if(String.IsNullOrEmpty(path)) return false;
        try
        {
            using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            {
                DateTime t=File.GetCreationTimeUtc(path);
                Available=true;
                if(!attached)
                {
                    cursor=f.Length; birth=t; attached=true;
                    return false;
                }
                if(f.Length<cursor || t!=birth)
                {
                    birth=t; cursor=0; partial="";
                }
                if(cursor==f.Length) return false;
                f.Position=cursor;
                byte[] bytes=new byte[(int)Math.Min(262144L,f.Length-cursor)];
                int n=f.Read(bytes,0,bytes.Length);
                cursor+=n;
                string lines=partial+System.Text.Encoding.ASCII.GetString(bytes,0,n);
                int last=lines.LastIndexOf('\n');
                partial=lines.Substring(Math.Max(last+1,lines.Length-4096));
                if(last<0) return false;
                bool started=false;
                foreach(var line in lines.Substring(0,last).Split('\n')) started|=Observe(line);
                return started && Connected;
            }
        }
        catch(IOException) { Available=false; }
        catch(UnauthorizedAccessException) { Available=false; }
        return false;
    }
}


internal sealed class DisplayNotifications : NativeWindow, IDisposable
{
    static readonly Guid ConsoleDisplayState=new Guid("6FE69556-704A-47A0-8F24-C28D936FDA47");
    [DllImport("user32.dll")] static extern IntPtr RegisterPowerSettingNotification(IntPtr window, ref Guid setting, uint flags);
    [DllImport("user32.dll")] static extern bool UnregisterPowerSettingNotification(IntPtr registration);
    readonly IntPtr registration;
    readonly Action changed;
    internal bool Listening { get { return registration!=IntPtr.Zero; } }
    internal DisplayNotifications(Action callback)
    {
        changed=callback;
        CreateHandle(new CreateParams());
        Guid setting=ConsoleDisplayState;
        registration=RegisterPowerSettingNotification(Handle,ref setting,0);
    }
    protected override void WndProc(ref Message m)
    {
        if(m.Msg==0x218 && m.WParam==new IntPtr(0x8013) && m.LParam!=IntPtr.Zero &&
           (Guid)Marshal.PtrToStructure(m.LParam,typeof(Guid))==ConsoleDisplayState)
            changed();
        base.WndProc(ref m);
    }
    public void Dispose()
    {
        if(Listening) UnregisterPowerSettingNotification(registration);
        DestroyHandle();
    }
}

internal static class StartupSettings
{
    const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName="DisplayGuard";

    internal static bool Enabled()
    {
        using(var key=Registry.CurrentUser.OpenSubKey(RunKey,false))
        {
            if(key==null)return false;
            var value=key.GetValue(ValueName) as string;
            return !String.IsNullOrWhiteSpace(value);
        }
    }

    internal static void SetEnabled(bool enabled)
    {
        using(var key=Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if(key==null)throw new InvalidOperationException("无法打开当前用户的启动设置。");
            if(enabled)
            {
                string path=Application.ExecutablePath;
                key.SetValue(ValueName,"\""+path+"\"",RegistryValueKind.String);
            }
            else key.DeleteValue(ValueName,false);
        }
    }
}

internal sealed class Tray : ApplicationContext
{
    [DllImport("user32.dll",SetLastError=true)] static extern bool LockWorkStation();
    readonly NotifyIcon icon=new NotifyIcon();
    readonly Timer timer=new Timer {Interval=1000};
    readonly BackgroundWorker worker=new BackgroundWorker();
    readonly Icon green=MakeIcon(Color.ForestGreen), red=MakeIcon(Color.Firebrick), grey=MakeIcon(Color.DimGray), amber=MakeIcon(Color.DarkOrange);
    readonly Incoming feed;
    readonly Stopwatch clock=Stopwatch.StartNew();
    readonly DisplayNotifications notifications;
    bool displayChanged,displayNotificationPending;
    long last=-PowerIntervalMs;
    bool wasConnected,lockIssued,checking, feedPreviously,exiting,observedOff,powerOffHold,connectionWaitingForGreen;
    long ignoreDisplayNotificationsUntil;
    uint lastInputTickWhenOff;
    int lastStatus=-1;
    string report="正在读取显示器状态…", power="正在检测", lockResult="";
    DateTime? completed;
    Form details;
    TextBox detailsText;
    int generation;
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
    static Icon MakeIcon(Color color)
    {
        using(var bitmap=new Bitmap(32,32))
        using(var g=Graphics.FromImage(bitmap))
        using(var brush=new SolidBrush(color))
        {
            g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.FillEllipse(Brushes.White,1,1,30,30);
            g.FillEllipse(brush,4,4,24,24);
            IntPtr h=bitmap.GetHicon();
            try {return (Icon)Icon.FromHandle(h).Clone();} finally {DestroyIcon(h);}
        }
    }
    internal static int Parse(string text)
    {
        if(text.Contains("实体屏电源状态  显示器报告已开启")) return 1;
        if(text.Contains("实体屏电源状态  无法确定") || text.Contains("无法判断") || text.Contains("失败") || text.Contains("未检测到") || !text.Contains("实体屏电源状态")) return 0;
        return 2;
    }
    uint pendingPower;
    internal Tray(Incoming incoming)
    {
        feed=incoming;
        var menu=new ContextMenuStrip();
        menu.Items.Add("查看状态",null,delegate { ShowDetails(); });
        menu.Items.Add("立即检测",null,delegate { BeginCheck(true); });
        var turnOn=menu.Items.Add("开启物理显示器");
        var turnOff=menu.Items.Add("关闭物理显示器");
        turnOn.Click+=delegate { pendingPower=1; turnOn.Enabled=turnOff.Enabled=false; BeginCheck(true); };
        turnOff.Click+=delegate { pendingPower=4; turnOn.Enabled=turnOff.Enabled=false; BeginCheck(true); };
        var settings=new ToolStripMenuItem("设置");
        menu.Items.Add(settings);
        var startup=new ToolStripMenuItem("登录 Windows 时自动启动");
        settings.DropDownItems.Add(startup);
        startup.CheckOnClick=true;
        try { startup.Checked=StartupSettings.Enabled(); }
        catch { startup.Checked=false; }
        startup.Click+=delegate {
            bool requested=startup.Checked;
            try { StartupSettings.SetEnabled(requested); }
            catch(Exception ex)
            {
                startup.Checked=!requested;
                MessageBox.Show("保存启动设置失败：\r\n"+ex.Message,"DisplayGuard",MessageBoxButtons.OK,MessageBoxIcon.Error);
            }
        };
        menu.Items.Add("退出",null,delegate { ExitThread(); });
        icon.Icon=grey; icon.ContextMenuStrip=menu;
        icon.DoubleClick+=delegate { ShowDetails(); };
        icon.Visible=true;
        feedPreviously=feed.Available;
        timer.Tick+=Tick;
        worker.DoWork+=delegate(object o,DoWorkEventArgs e) {
            var request=(Tuple<int,uint,bool>)e.Argument;
            string message;
            int accepted;
            string reading=Native.Read(request.Item2,out message,out accepted);
            e.Result=new object[]{request.Item1,reading,message,request.Item2,accepted,request.Item3};
        };
        worker.RunWorkerCompleted+=delegate(object o,RunWorkerCompletedEventArgs e) {
            if(exiting) return;
            checking=false;
            turnOn.Enabled=turnOff.Enabled=pendingPower==0;
            completed=DateTime.Now;
            UpdateConnection();
            if(e.Error!=null) {report="检测失败 "+e.Error.Message; Set(0); RefreshStatus(); return;}
            var result=(object[])e.Result;
            string message=(string)result[2];
            uint command=(uint)result[3];
            int commandAccepted=(int)result[4];
            bool fromDisplayNotification=(bool)result[5];
            if(message.Length>0)
            {
                icon.ShowBalloonTip(4000,"显示器控制",message,ToolTipIcon.Info);
                displayChanged=true;
            }
            if(command==4 && commandAccepted>0)
            {
                // Keep the display-off command from being undone by the next DDC/CI
                // status query. Manual detection or turning the display on clears it.
                powerOffHold=true;
                displayChanged=false;
                displayNotificationPending=false;
                // Some displays emit a power notification as part of turning off.
                // Ignore that settling event, but accept a later mouse/keyboard wake.
                ignoreDisplayNotificationsUntil=clock.ElapsedMilliseconds+2000;
                lastInputTickWhenOff=Native.LastInputTick();
            }
            else if(command==4)
            {
                // Do not immediately resume DDC/CI polling when a monitor does
                // not acknowledge the command; the user can retry manually.
                powerOffHold=true;
                displayChanged=false;
                displayNotificationPending=false;
                ignoreDisplayNotificationsUntil=clock.ElapsedMilliseconds+2000;
                lastInputTickWhenOff=Native.LastInputTick();
            }
            int observedGeneration=(int)result[0];
            report=(string)result[1];
            int status=Parse(report);
            // A successful explicit command is authoritative. The command path
            // intentionally does not read D6 afterwards, so Parse() alone cannot
            // distinguish a successful off/on command from an unknown reading.
            if(command==4 && commandAccepted>0)status=2;
            if(command==1 && commandAccepted>0)status=1;
            bool becameGreen=lastStatus>=0 && lastStatus!=1 && status==1;
            if(command==4)
            {
                // The off menu item is an intentional state change. Keep the
                // tray red even when DDC/CI cannot return a follow-up status.
                status=2;
                observedOff=true;
            }
            if(fromDisplayNotification && status==2)
            {
                // The notification was not a real wake (or the monitor stayed off).
                // Go back to the no-polling state so DDC/CI queries do not wake it.
                powerOffHold=true;
                lastInputTickWhenOff=Native.LastInputTick();
            }
            Set(status);
            bool currentConnection=feed.Available && feed.Connected;
            if(feed.LastEnded)connectionWaitingForGreen=false;
            if(currentConnection && status!=1)connectionWaitingForGreen=true;
            if(status==2)
            {
                observedOff=true;
                lockIssued=false;
                lockResult="";
            }
            if(status==1 && (observedOff || becameGreen || (currentConnection && (!lockIssued || connectionWaitingForGreen))))
            {
                observedOff=false;
                lockIssued=currentConnection;
                connectionWaitingForGreen=false;
                bool ok=LockWorkStation();
                lockResult=ok?"已请求锁定 Windows。请确认系统锁屏。":"请求锁屏失败，请手动锁定 Windows。";
                icon.ShowBalloonTip(5000,"显示器状态",lockResult,ok?ToolTipIcon.Warning:ToolTipIcon.Error);
            }
            lastStatus=status;
            RefreshStatus();
        };
        notifications=new DisplayNotifications(delegate {
            if(powerOffHold && clock.ElapsedMilliseconds<ignoreDisplayNotificationsUntil)return;
            displayChanged=true;
            displayNotificationPending=true;
        });
        RefreshStatus();
        BeginCheck();
        timer.Start();
    }
    void Set(int status)
    {
        icon.Icon=status==1?green:status==2?red:amber;
        power=status==1?"开启":status==2?"关闭或待机":"未知";
    }
    void RefreshStatus()
    {
        string connection=!feed.Available?"日志不可读":wasConnected?"已检测到传入连接":"未检测到传入连接";
        string lastTime=completed.HasValue?completed.Value.ToString("HH:mm:ss"):"等待首次结果";
        icon.Text="显示器："+power+" · "+lastTime+"\nTeamViewer："+connection;
            if(details!=null)
            detailsText.Text="最近完成检测："+lastTime+"（"+(notifications.Listening?"已监听显示通知，":"")+(powerOffHold?"关闭后已暂停轮询":"每 "+(PowerIntervalMs/1000)+" 秒例行检测")+")\r\n显示器："+power+
                "\r\nTeamViewer："+connection+"\r\n自动锁定："+(observedOff?"已检测到关屏，等待开屏":lockResult.Length>0?lockResult:"监测中")+"\r\n\r\n"+report;
    }
    void ShowDetails()
    {
        if(details==null)
        {
            details=new Form { Text="显示器状态", ClientSize=new Size(550,360), StartPosition=FormStartPosition.CenterScreen };
            detailsText=new TextBox { Multiline=true, ReadOnly=true, ScrollBars=ScrollBars.Vertical, Dock=DockStyle.Fill };
            details.Controls.Add(detailsText);
            details.FormClosed+=delegate { details=null; detailsText=null; };
            RefreshStatus();
            details.Show();
        }
        else
        {
            if(details.WindowState==FormWindowState.Minimized) details.WindowState=FormWindowState.Normal;
            details.Activate();
        }
    }
    void BeginCheck(bool userInitiated=false,bool fromDisplayNotification=false)
    {
        if(powerOffHold && !userInitiated && !fromDisplayNotification)return;
        if(userInitiated || fromDisplayNotification)powerOffHold=false;
        if(checking)return;
        bool notificationCheck=fromDisplayNotification;
        displayChanged=false;
        displayNotificationPending=false;
        checking=true; last=clock.ElapsedMilliseconds;
        var request=Tuple.Create(generation,pendingPower,notificationCheck);
        pendingPower=0;
        worker.RunWorkerAsync(request);
    }
    void UpdateConnection()
    {
        bool started=feed.Poll();
        bool connected=feed.Available && feed.Connected;
        bool changed=started || connected!=wasConnected || feedPreviously!=feed.Available;
        if(started || connected!=wasConnected) {generation++;lockIssued=false;lockResult="";}
        if(started || (connected && !wasConnected)) last=clock.ElapsedMilliseconds-PowerIntervalMs;
        feedPreviously=feed.Available;
        wasConnected=connected;
        if(changed) RefreshStatus();
    }
    const int PowerIntervalMs=3000;
    void Tick(object sender,EventArgs e)
    {
        UpdateConnection();
        if(powerOffHold && Native.LastInputTick()!=lastInputTickWhenOff)
        {
            // A monitor may wake from mouse/keyboard input without sending the
            // console-display notification. This check is harmless and only runs
            // after a new input event while the display-off hold is active.
            lastInputTickWhenOff=Native.LastInputTick();
            displayChanged=true;
            displayNotificationPending=true;
        }
        if(pendingPower!=0 || displayChanged || clock.ElapsedMilliseconds-last>=PowerIntervalMs)
            BeginCheck(false,displayNotificationPending);
    }
    protected override void ExitThreadCore()
    {
        exiting=true;
        timer.Stop(); timer.Dispose();
        notifications.Dispose();
        if(details!=null) details.Close();
        icon.Visible=false; icon.Dispose();
        green.Dispose();red.Dispose();grey.Dispose();amber.Dispose();
        base.ExitThreadCore();
    }
}
internal static class Program
{
    [STAThread] static void Main()
    {
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        bool created;
        using(var m=new System.Threading.Mutex(true,@"Local\DisplayGuard_2026",out created))
        {
            if(!created) {MessageBox.Show("程序已运行，请查看任务栏托盘。","DisplayGuard"); return;}
            Application.Run(new Tray(new Incoming(Incoming.Find())));
        }
    }
}

