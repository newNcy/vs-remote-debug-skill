using EnvDTE;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using System;
using System.ComponentModel.Design;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;

namespace VSDebugRemote
{
    /// <summary>
    /// VS Debug Remote 扩展主Package
    /// 在VS启动时自动加载，启动WebSocket服务器
    /// 支持多VS实例，通过 UDP 广播实时发现
    /// </summary>
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [Guid(PackageGuidString)]
    [ProvideAutoLoad("F1536EF8-92EC-443C-9ED7-FDADF150DA82", PackageAutoLoadFlags.BackgroundLoad)]
    [ProvideAutoLoad("ADFC4E64-0397-11D1-9F4E-00A0C911004F", PackageAutoLoadFlags.BackgroundLoad)]
    [ProvideMenuResource("Menus.ctmenu", 1)]
    public sealed class VSDebugRemotePackage : AsyncPackage
    {
        public const string PackageGuidString = "B1C2D3E4-F5A6-7890-1234-567890ABCDEF";

        private WebSocketServer _wsServer;
        private DebugOperations _debugOps;
        private MessageHandler _messageHandler;
        private IVsOutputWindowPane _outputPane;
        private DiscoveryService _discovery;
        private int _actualPort;

        public static VSDebugRemotePackage Instance { get; private set; }

        /// <summary>
        /// 起始端口（从此端口开始查找可用端口）
        /// </summary>
        public const int BasePort = 9229;

        protected override async System.Threading.Tasks.Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            await base.InitializeAsync(cancellationToken, progress);

            // 切换到UI线程初始化
            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            Instance = this;

            // 初始化输出窗口
            InitializeOutputPane();

            // 自动查找可用端口
            _actualPort = FindAvailablePort(BasePort);

            // 初始化调试操作
            _debugOps = new DebugOperations(this);

            // 初始化消息处理器
            _messageHandler = new MessageHandler(_debugOps);

            // 启动WebSocket服务器
            _wsServer = new WebSocketServer(_actualPort, _messageHandler);
            _wsServer.Start();

            // 注册调试事件
            _debugOps.RegisterDebugEvents(_wsServer);

            // 获取解决方案信息
            var dte = (DTE)await GetServiceAsync(typeof(DTE));
            string slnName = null;
            string slnPath = null;
            try
            {
                if (dte?.Solution != null && !string.IsNullOrEmpty(dte.Solution.FullName))
                {
                    slnPath = dte.Solution.FullName;
                    slnName = System.IO.Path.GetFileNameWithoutExtension(slnPath);
                }
            }
            catch { }

            // 启动 UDP 发现服务（替代文件注册）
            _discovery = new DiscoveryService(_actualPort, slnName, slnPath);
            _discovery.Start();

            Log($"[VSDebugRemote] WebSocket server started on ws://localhost:{_actualPort}");
            Log($"[VSDebugRemote] UDP discovery service listening on port {DiscoveryService.DiscoveryPort}");
            Log($"[VSDebugRemote] Ready to accept remote debug commands.");
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _discovery?.Dispose();
                _wsServer?.Stop();
                _debugOps?.Dispose();
            }
            base.Dispose(disposing);
        }

        private void InitializeOutputPane()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var outputWindow = GetService(typeof(SVsOutputWindow)) as IVsOutputWindow;
            if (outputWindow != null)
            {
                var paneGuid = new Guid("C3D4E5F6-A7B8-9012-3456-789012ABCDEF");
                outputWindow.CreatePane(ref paneGuid, "VS Debug Remote", 1, 1);
                outputWindow.GetPane(ref paneGuid, out _outputPane);
            }
        }

        /// <summary>
        /// 更新解决方案信息（当打开/切换解决方案时调用）
        /// </summary>
        public void NotifySolutionChanged(string solutionName, string solutionPath)
        {
            _discovery?.UpdateSolution(solutionName, solutionPath);
            Log($"[VSDebugRemote] Solution updated: {solutionName}");
        }

        /// <summary>
        /// 从指定端口开始查找可用端口
        /// </summary>
        private static int FindAvailablePort(int startPort)
        {
            for (int port = startPort; port < startPort + 100; port++)
            {
                try
                {
                    var listener = new TcpListener(IPAddress.Loopback, port);
                    listener.Start();
                    listener.Stop();
                    return port;
                }
                catch (SocketException)
                {
                    continue;
                }
            }
            return startPort; // fallback
        }

        public void Log(string message)
        {
            try
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                _outputPane?.OutputStringThreadSafe($"{DateTime.Now:HH:mm:ss.fff} {message}\n");
            }
            catch
            {
                _outputPane?.OutputStringThreadSafe($"{DateTime.Now:HH:mm:ss.fff} {message}\n");
            }
        }
    }
}
