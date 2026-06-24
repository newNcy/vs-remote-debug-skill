using EnvDTE;
using EnvDTE80;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using VSDebugRemote.Models;

namespace VSDebugRemote
{
    /// <summary>
    /// 封装所有VS调试器操作
    /// 通过DTE2自动化接口控制调试器
    /// 实现了与 Unofficial-VS-MCP 对等的全部功能
    /// </summary>
    public class DebugOperations : IDisposable
    {
        private readonly AsyncPackage _package;
        private DTE2 _dte;
        private DebuggerEvents _debuggerEvents;
        private WebSocketServer _wsServer;
        private List<string> _watchExpressions = new List<string>();

        public DebugOperations(AsyncPackage package)
        {
            _package = package;
            ThreadHelper.ThrowIfNotOnUIThread();
            _dte = Package.GetGlobalService(typeof(DTE)) as DTE2;
        }

        public void RegisterDebugEvents(WebSocketServer wsServer)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _wsServer = wsServer;

            if (_dte?.Events != null)
            {
                _debuggerEvents = _dte.Events.DebuggerEvents;
                _debuggerEvents.OnEnterBreakMode += OnEnterBreakMode;
                _debuggerEvents.OnEnterRunMode += OnEnterRunMode;
                _debuggerEvents.OnEnterDesignMode += OnEnterDesignMode;
                _debuggerEvents.OnExceptionNotHandled += OnExceptionNotHandled;
            }
        }

        #region 调试事件推送

        private void OnEnterBreakMode(dbgEventReason Reason, ref dbgExecutionAction ExecutionAction)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var info = GetCurrentLocationInfo();
            _wsServer?.BroadcastEvent("breakpoint_hit", new
            {
                reason = Reason.ToString(),
                file = info.currentFile,
                line = info.currentLine,
                function = info.currentFunction
            });
        }

        private void OnEnterRunMode(dbgEventReason Reason)
        {
            _wsServer?.BroadcastEvent("running", new { reason = Reason.ToString() });
        }

        private void OnEnterDesignMode(dbgEventReason Reason)
        {
            _wsServer?.BroadcastEvent("session_ended", new { reason = Reason.ToString() });
        }

        private void OnExceptionNotHandled(string ExceptionType, string Name, int Code,
            string Description, ref dbgExceptionAction ExceptionAction)
        {
            _wsServer?.BroadcastEvent("exception", new
            {
                type = ExceptionType,
                name = Name,
                code = Code,
                description = Description
            });
        }

        #endregion

        #region 启动/停止调试

        /// <summary>
        /// 启动调试会话
        /// </summary>
        public async System.Threading.Tasks.Task<object> StartDebuggingAsync(string fileFullPath, string workingDirectory,
            string testName = null, string configurationName = null)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_dte.Debugger.CurrentMode != dbgDebugMode.dbgDesignMode)
            {
                return new { error = "A debug session is already active. Stop it first." };
            }

            // 如果指定了配置名，使用该配置启动
            if (!string.IsNullOrEmpty(configurationName))
            {
                // 查找指定的启动配置
                var solution = _dte.Solution;
                if (solution != null && solution.SolutionBuild != null)
                {
                    var activeConfig = solution.SolutionBuild.ActiveConfiguration;
                    // 设置工作目录和启动文件
                    foreach (Project project in _dte.Solution.Projects)
                    {
                        try
                        {
                            var config = project.ConfigurationManager?.ActiveConfiguration;
                            if (config != null)
                            {
                                SetProjectDebugProperties(project, fileFullPath, workingDirectory);
                            }
                        }
                        catch { }
                    }
                }
            }
            else
            {
                // 使用启动项目，设置调试属性
                var startupProject = GetStartupProject();
                if (startupProject != null)
                {
                    SetProjectDebugProperties(startupProject, fileFullPath, workingDirectory);
                }
            }

            // 启动调试
            _dte.Debugger.Go(false);

            return new
            {
                status = "debugging_started",
                file = fileFullPath,
                workingDirectory = workingDirectory
            };
        }

        /// <summary>
        /// 停止调试会话
        /// </summary>
        public async System.Threading.Tasks.Task<object> StopDebuggingAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_dte.Debugger.CurrentMode == dbgDebugMode.dbgDesignMode)
            {
                return new { error = "No active debug session." };
            }

            _dte.Debugger.Stop(true);
            return new { status = "debugging_stopped" };
        }

        /// <summary>
        /// 附加到进程
        /// 支持通过 PID 或进程名匹配
        /// </summary>
        public async System.Threading.Tasks.Task<object> AttachToProcessAsync(int pid = 0, string processName = null)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (pid == 0 && string.IsNullOrEmpty(processName))
            {
                return new { error = "Must provide either 'pid' or 'processName' parameter." };
            }

            var debugger = _dte.Debugger as Debugger2;
            if (debugger == null)
            {
                return new { error = "Failed to get Debugger2 interface." };
            }

            // 获取本地传输
            var transport = debugger.Transports.Item("Default");
            var processes = debugger.LocalProcesses;

            foreach (Process2 proc in processes)
            {
                try
                {
                    bool match = false;

                    if (pid > 0 && proc.ProcessID == pid)
                    {
                        match = true;
                    }
                    else if (!string.IsNullOrEmpty(processName))
                    {
                        // 支持模糊匹配（不区分大小写，可以不带 .exe）
                        string pName = System.IO.Path.GetFileNameWithoutExtension(proc.Name);
                        if (pName.IndexOf(processName, StringComparison.OrdinalIgnoreCase) >= 0 ||
                            proc.Name.IndexOf(processName, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            match = true;
                        }
                    }

                    if (match)
                    {
                        proc.Attach();
                        return new
                        {
                            status = "attached",
                            processId = proc.ProcessID,
                            processName = proc.Name
                        };
                    }
                }
                catch (Exception ex)
                {
                    return new { error = $"Failed to attach to process: {ex.Message}" };
                }
            }

            return new { error = $"Process not found. pid={pid}, name={processName}" };
        }

        /// <summary>
        /// 列出可附加的进程
        /// 支持按名称过滤
        /// </summary>
        public async System.Threading.Tasks.Task<object> ListProcessesAsync(string filter = null)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            var debugger = _dte.Debugger as Debugger2;
            if (debugger == null)
            {
                return new { error = "Failed to get Debugger2 interface." };
            }

            var result = new List<object>();
            var processes = debugger.LocalProcesses;

            foreach (Process2 proc in processes)
            {
                try
                {
                    string pName = proc.Name;

                    // 如果有过滤条件，进行匹配
                    if (!string.IsNullOrEmpty(filter))
                    {
                        if (pName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                    }

                    result.Add(new
                    {
                        pid = proc.ProcessID,
                        name = pName
                    });
                }
                catch { }
            }

            return new { processes = result, count = result.Count };
        }

        /// <summary>
        /// 分离已附加的进程（不终止进程）
        /// </summary>
        public async System.Threading.Tasks.Task<object> DetachProcessAsync(int pid = 0)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_dte.Debugger.CurrentMode == dbgDebugMode.dbgDesignMode)
            {
                return new { error = "No active debug session." };
            }

            if (pid > 0)
            {
                // 分离指定进程
                foreach (Process2 proc in _dte.Debugger.DebuggedProcesses)
                {
                    try
                    {
                        if (proc.ProcessID == pid)
                        {
                            proc.Detach(false);
                            return new { status = "detached", processId = pid };
                        }
                    }
                    catch { }
                }
                return new { error = $"Process {pid} not found in debugged processes." };
            }
            else
            {
                // 分离所有进程
                _dte.Debugger.DetachAll();
                return new { status = "all_detached" };
            }
        }

        /// <summary>
        /// 重启调试会话
        /// </summary>
        public async System.Threading.Tasks.Task<object> RestartDebuggingAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_dte.Debugger.CurrentMode == dbgDebugMode.dbgDesignMode)
            {
                return new { error = "No active debug session to restart." };
            }

            _dte.Debugger.Stop(true);
            System.Threading.Thread.Sleep(500);
            _dte.Debugger.Go(false);
            return new { status = "debugging_restarted" };
        }

        #endregion

        #region 单步执行

        /// <summary>
        /// Step Over - 执行下一行（不进入函数）
        /// </summary>
        public async System.Threading.Tasks.Task<object> StepOverAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_dte.Debugger.CurrentMode != dbgDebugMode.dbgBreakMode)
            {
                return new { error = "Debugger is not in break mode." };
            }

            _dte.Debugger.StepOver(false);
            // 等待进入break mode
            await System.Threading.Tasks.Task.Delay(100);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            return GetCurrentLocationInfo();
        }

        /// <summary>
        /// Step Into - 进入函数
        /// </summary>
        public async System.Threading.Tasks.Task<object> StepIntoAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_dte.Debugger.CurrentMode != dbgDebugMode.dbgBreakMode)
            {
                return new { error = "Debugger is not in break mode." };
            }

            _dte.Debugger.StepInto(false);
            await System.Threading.Tasks.Task.Delay(100);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            return GetCurrentLocationInfo();
        }

        /// <summary>
        /// Step Out - 跳出当前函数
        /// </summary>
        public async System.Threading.Tasks.Task<object> StepOutAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_dte.Debugger.CurrentMode != dbgDebugMode.dbgBreakMode)
            {
                return new { error = "Debugger is not in break mode." };
            }

            _dte.Debugger.StepOut(false);
            await System.Threading.Tasks.Task.Delay(100);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            return GetCurrentLocationInfo();
        }

        /// <summary>
        /// Continue - 继续执行到下一个断点
        /// </summary>
        public async System.Threading.Tasks.Task<object> ContinueExecutionAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_dte.Debugger.CurrentMode != dbgDebugMode.dbgBreakMode)
            {
                return new { error = "Debugger is not in break mode." };
            }

            _dte.Debugger.Go(false);
            return new { status = "continued" };
        }

        #endregion

        #region 断点管理

        /// <summary>
        /// 添加断点（通过文件路径和行内容定位）
        /// </summary>
        public async System.Threading.Tasks.Task<object> AddBreakpointAsync(string fileFullPath, string lineContent)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (!File.Exists(fileFullPath))
            {
                return new { error = $"File not found: {fileFullPath}" };
            }

            // 通过行内容查找行号
            int lineNumber = FindLineNumber(fileFullPath, lineContent);
            if (lineNumber == -1)
            {
                return new { error = $"Line content not found in file: {lineContent}" };
            }

            try
            {
                _dte.Debugger.Breakpoints.Add("", fileFullPath, lineNumber);
                return new BreakpointInfo
                {
                    File = fileFullPath,
                    Line = lineNumber,
                    Enabled = true
                };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to add breakpoint: {ex.Message}" };
            }
        }

        /// <summary>
        /// 移除断点（通过文件路径和行号）
        /// </summary>
        public async System.Threading.Tasks.Task<object> RemoveBreakpointAsync(string fileFullPath, int line)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                var breakpoints = _dte.Debugger.Breakpoints;
                bool found = false;

                // 遍历所有断点找到匹配的
                for (int i = breakpoints.Count; i >= 1; i--)
                {
                    var bp = breakpoints.Item(i);
                    if (string.Equals(bp.File, fileFullPath, StringComparison.OrdinalIgnoreCase)
                        && bp.FileLine == line)
                    {
                        bp.Delete();
                        found = true;
                    }
                }

                if (!found)
                {
                    return new { error = $"No breakpoint found at {fileFullPath}:{line}" };
                }

                return new { status = "removed", file = fileFullPath, line = line };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to remove breakpoint: {ex.Message}" };
            }
        }

        /// <summary>
        /// 清除所有断点
        /// </summary>
        public async System.Threading.Tasks.Task<object> ClearAllBreakpointsAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                var breakpoints = _dte.Debugger.Breakpoints;
                int count = breakpoints.Count;

                for (int i = breakpoints.Count; i >= 1; i--)
                {
                    breakpoints.Item(i).Delete();
                }

                return new { status = "cleared", count = count };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to clear breakpoints: {ex.Message}" };
            }
        }

        /// <summary>
        /// 列出所有活动断点
        /// </summary>
        public async System.Threading.Tasks.Task<object> ListBreakpointsAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                var result = new List<BreakpointInfo>();
                var breakpoints = _dte.Debugger.Breakpoints;

                foreach (Breakpoint bp in breakpoints)
                {
                    result.Add(new BreakpointInfo
                    {
                        File = bp.File,
                        Line = bp.FileLine,
                        Enabled = bp.Enabled,
                        Condition = bp.Condition,
                        HitCount = bp.CurrentHits
                    });
                }

                return new { breakpoints = result, count = result.Count };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to list breakpoints: {ex.Message}" };
            }
        }

        #endregion

        #region 变量和表达式

        /// <summary>
        /// 获取当前执行点的变量值
        /// </summary>
        public async System.Threading.Tasks.Task<object> GetVariablesAsync(string scope = "local")
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_dte.Debugger.CurrentMode != dbgDebugMode.dbgBreakMode)
            {
                return new { error = "Debugger is not in break mode." };
            }

            try
            {
                var result = new List<VariableInfo>();
                var stackFrame = _dte.Debugger.CurrentStackFrame;

                if (stackFrame == null)
                {
                    return new { error = "No stack frame available." };
                }

                Expressions locals = stackFrame.Locals;

                foreach (Expression expr in locals)
                {
                    if (scope == "all" || scope == "local")
                    {
                        result.Add(new VariableInfo
                        {
                            Name = expr.Name,
                            Value = expr.Value,
                            Type = expr.Type,
                            HasChildren = expr.DataMembers?.Count > 0
                        });
                    }
                }

                return new { variables = result, scope = scope, count = result.Count };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to get variables: {ex.Message}" };
            }
        }

        /// <summary>
        /// 在调试上下文中求值表达式
        /// </summary>
        public async System.Threading.Tasks.Task<object> EvaluateExpressionAsync(string expression)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_dte.Debugger.CurrentMode != dbgDebugMode.dbgBreakMode)
            {
                return new { error = "Debugger is not in break mode." };
            }

            try
            {
                var expr = _dte.Debugger.GetExpression(expression, true, 500);

                return new EvaluationResult
                {
                    Expression = expression,
                    Value = expr.Value,
                    Type = expr.Type,
                    IsValid = expr.IsValidValue
                };
            }
            catch (Exception ex)
            {
                return new EvaluationResult
                {
                    Expression = expression,
                    Value = ex.Message,
                    Type = "error",
                    IsValid = false
                };
            }
        }

        #endregion

        #region 辅助方法

        /// <summary>
        /// 获取当前调试会话信息
        /// </summary>
        public async System.Threading.Tasks.Task<object> GetSessionInfoAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            var mode = _dte.Debugger.CurrentMode;

            if (mode == dbgDebugMode.dbgDesignMode)
            {
                return new DebugSessionInfo { IsActive = false };
            }

            var info = new DebugSessionInfo
            {
                IsActive = true,
                ProcessName = _dte.Debugger.CurrentProcess?.Name ?? "unknown",
                ProcessId = _dte.Debugger.CurrentProcess?.ProcessID ?? 0
            };

            if (mode == dbgDebugMode.dbgBreakMode)
            {
                var loc = GetCurrentLocationInfo();
                info.CurrentFile = loc.currentFile;
                info.CurrentLine = loc.currentLine;
                info.CurrentFunction = loc.currentFunction;
            }

            return info;
        }

        /// <summary>
        /// 获取调用栈
        /// </summary>
        public async System.Threading.Tasks.Task<object> GetCallStackAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_dte.Debugger.CurrentMode != dbgDebugMode.dbgBreakMode)
            {
                return new { error = "Debugger is not in break mode." };
            }

            try
            {
                var result = new List<StackFrameInfo>();
                var thread = _dte.Debugger.CurrentThread;

                if (thread?.StackFrames != null)
                {
                    int index = 0;
                    foreach (EnvDTE.StackFrame frame in thread.StackFrames)
                    {
                        string fileName = "";
                        int lineNum = 0;
                        string moduleName = "";

                        try { moduleName = frame.Module; } catch { }

                        // 使用 Debugger 的 CurrentStackFrame 切换来获取文件信息
                        // EnvDTE.StackFrame 本身没有直接的 FileName/LineNumber 属性
                        // 但可以通过 Language 判断是否有源码
                        try
                        {
                            // StackFrame 的 Collection 可以通过索引方式获取信息
                            // 使用 FunctionName 格式解析模块信息
                            string funcName = frame.FunctionName;
                            if (!string.IsNullOrEmpty(funcName))
                            {
                                // 尝试从当前活动文档获取信息
                            }
                        }
                        catch { }

                        result.Add(new StackFrameInfo
                        {
                            Index = index++,
                            FunctionName = frame.FunctionName,
                            File = fileName,
                            Line = lineNum,
                            Module = moduleName
                        });

                        // 限制栈深度
                        if (index >= 50) break;
                    }
                }

                return new { frames = result, count = result.Count };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to get call stack: {ex.Message}" };
            }
        }

        private (string currentFile, int currentLine, string currentFunction) GetCurrentLocationInfo()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                var frame = _dte.Debugger.CurrentStackFrame;
                if (frame != null)
                {
                    string fileName = "";
                    int lineNum = 0;
                    string functionName = "";

                    try { functionName = frame.FunctionName; } catch { }

                    // 通过活动文档获取当前调试位置的文件和行号
                    try
                    {
                        var doc = _dte.ActiveDocument;
                        if (doc != null)
                        {
                            fileName = doc.FullName;
                            var textSel = doc.Selection as TextSelection;
                            if (textSel != null)
                            {
                                lineNum = textSel.CurrentLine;
                            }
                        }
                    }
                    catch { }

                    return (fileName, lineNum, functionName);
                }
            }
            catch { }

            return ("", 0, "");
        }

        private int FindLineNumber(string filePath, string lineContent)
        {
            try
            {
                var lines = File.ReadAllLines(filePath);
                var trimmedContent = lineContent.Trim();

                for (int i = 0; i < lines.Length; i++)
                {
                    if (lines[i].Trim().Contains(trimmedContent) ||
                        lines[i].Trim() == trimmedContent)
                    {
                        return i + 1; // 1-based line number
                    }
                }
            }
            catch { }

            return -1;
        }

        private Project GetStartupProject()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                var startupProjects = (Array)_dte.Solution.SolutionBuild.StartupProjects;
                if (startupProjects != null && startupProjects.Length > 0)
                {
                    string projectName = startupProjects.GetValue(0) as string;
                    var found = FindProjectByUniqueName(_dte.Solution.Projects, projectName);
                    if (found != null) return found;
                }
            }
            catch { }

            return null;
        }

        private Project FindProjectByUniqueName(Projects projects, string uniqueName)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            foreach (Project p in projects)
            {
                if (p.UniqueName == uniqueName)
                    return p;
                // 递归搜索解决方案文件夹中的子项目
                if (p.Kind == EnvDTE.Constants.vsProjectKindSolutionItems && p.ProjectItems != null)
                {
                    foreach (ProjectItem item in p.ProjectItems)
                    {
                        if (item.SubProject != null)
                        {
                            if (item.SubProject.UniqueName == uniqueName)
                                return item.SubProject;
                            if (item.SubProject.Kind == EnvDTE.Constants.vsProjectKindSolutionItems && item.SubProject.ProjectItems != null)
                            {
                                var result = FindProjectInItems(item.SubProject.ProjectItems, uniqueName);
                                if (result != null) return result;
                            }
                        }
                    }
                }
            }
            return null;
        }

        private Project FindProjectInItems(ProjectItems items, string uniqueName)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            foreach (ProjectItem item in items)
            {
                if (item.SubProject != null)
                {
                    if (item.SubProject.UniqueName == uniqueName)
                        return item.SubProject;
                    if (item.SubProject.Kind == EnvDTE.Constants.vsProjectKindSolutionItems && item.SubProject.ProjectItems != null)
                    {
                        var result = FindProjectInItems(item.SubProject.ProjectItems, uniqueName);
                        if (result != null) return result;
                    }
                }
            }
            return null;
        }

        private Project FindProjectByName(Projects projects, string name)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            foreach (Project p in projects)
            {
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                    return p;
                if (p.Kind == EnvDTE.Constants.vsProjectKindSolutionItems && p.ProjectItems != null)
                {
                    foreach (ProjectItem item in p.ProjectItems)
                    {
                        if (item.SubProject != null)
                        {
                            if (string.Equals(item.SubProject.Name, name, StringComparison.OrdinalIgnoreCase))
                                return item.SubProject;
                            if (item.SubProject.Kind == EnvDTE.Constants.vsProjectKindSolutionItems && item.SubProject.ProjectItems != null)
                            {
                                var result = FindProjectByNameInItems(item.SubProject.ProjectItems, name);
                                if (result != null) return result;
                            }
                        }
                    }
                }
            }
            return null;
        }

        private Project FindProjectByNameInItems(ProjectItems items, string name)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            foreach (ProjectItem item in items)
            {
                if (item.SubProject != null)
                {
                    if (string.Equals(item.SubProject.Name, name, StringComparison.OrdinalIgnoreCase))
                        return item.SubProject;
                    if (item.SubProject.Kind == EnvDTE.Constants.vsProjectKindSolutionItems && item.SubProject.ProjectItems != null)
                    {
                        var result = FindProjectByNameInItems(item.SubProject.ProjectItems, name);
                        if (result != null) return result;
                    }
                }
            }
            return null;
        }

        private void SetProjectDebugProperties(Project project, string exePath, string workDir)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                var config = project.ConfigurationManager.ActiveConfiguration;
                var props = config.Properties;

                // 对于C++项目，设置调试命令和工作目录
                try { props.Item("LocalDebuggerCommand").Value = exePath; } catch { }
                try { props.Item("LocalDebuggerWorkingDirectory").Value = workDir; } catch { }

                // 备选：VCProject 属性
                try { props.Item("DebuggerFlavor").Value = "WindowsLocalDebugger"; } catch { }
            }
            catch { }
        }

        #endregion

        #region 文件导航

        /// <summary>
        /// 在VS中打开文件并跳转到指定行
        /// </summary>
        public async System.Threading.Tasks.Task<object> OpenFileAsync(string fileFullPath, int line = 1)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (!System.IO.File.Exists(fileFullPath))
            {
                return new { error = $"File not found: {fileFullPath}" };
            }

            try
            {
                // 打开文件
                _dte.ItemOperations.OpenFile(fileFullPath, EnvDTE.Constants.vsViewKindTextView);

                // 跳转到指定行
                if (line > 0)
                {
                    var selection = (EnvDTE.TextSelection)_dte.ActiveDocument.Selection;
                    selection.GotoLine(line, true);
                }

                // 激活VS窗口
                _dte.MainWindow.Activate();

                return new { status = "opened", file = fileFullPath, line = line };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to open file: {ex.Message}" };
            }
        }

        #endregion

        #region VS状态和解决方案

        /// <summary>
        /// 获取VS当前状态（解决方案+活动文档+调试模式）
        /// </summary>
        public async System.Threading.Tasks.Task<object> GetStatusAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            var status = new VsStatusInfo
            {
                Solution = GetSolutionInfoInternal(),
                ActiveDocument = GetActiveDocumentInternal(),
                DebugMode = GetDebugModeString()
            };

            return status;
        }

        /// <summary>
        /// 获取解决方案信息
        /// </summary>
        public async System.Threading.Tasks.Task<object> GetSolutionInfoAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            return GetSolutionInfoInternal();
        }

        /// <summary>
        /// 打开解决方案
        /// </summary>
        public async System.Threading.Tasks.Task<object> OpenSolutionAsync(string path)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (!File.Exists(path))
            {
                return new { error = $"File not found: {path}" };
            }

            try
            {
                _dte.Solution.Open(path);
                return new { status = "opened", path = path };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to open solution: {ex.Message}" };
            }
        }

        /// <summary>
        /// 关闭解决方案
        /// </summary>
        public async System.Threading.Tasks.Task<object> CloseSolutionAsync(bool save = true)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                _dte.Solution.Close(save);
                return new { status = "closed" };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to close solution: {ex.Message}" };
            }
        }

        /// <summary>
        /// 列出所有项目
        /// </summary>
        public async System.Threading.Tasks.Task<object> ListProjectsAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            var projects = new List<ProjectBasicInfo>();
            try
            {
                foreach (Project p in _dte.Solution.Projects)
                {
                    try
                    {
                        projects.Add(new ProjectBasicInfo
                        {
                            Name = p.Name,
                            FullName = p.FullName,
                            Kind = p.Kind
                        });
                    }
                    catch { }
                }
            }
            catch { }

            return new { projects = projects, count = projects.Count };
        }

        /// <summary>
        /// 获取项目详细信息
        /// </summary>
        public async System.Threading.Tasks.Task<object> GetProjectInfoAsync(string name)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                foreach (Project p in _dte.Solution.Projects)
                {
                    if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        return new
                        {
                            name = p.Name,
                            fullName = p.FullName,
                            kind = p.Kind,
                            fileName = p.FileName
                        };
                    }
                }
            }
            catch { }

            return new { error = $"Project not found: {name}" };
        }

        /// <summary>
        /// 获取活动文档信息
        /// </summary>
        public async System.Threading.Tasks.Task<object> GetActiveDocumentAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            var info = GetActiveDocumentInternal();
            if (info == null)
                return new { error = "No active document." };
            return info;
        }

        #endregion

        #region 构建

        /// <summary>
        /// 构建整个解决方案
        /// </summary>
        public async System.Threading.Tasks.Task<object> BuildSolutionAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                _dte.Solution.SolutionBuild.Build(true);
                int errors = _dte.Solution.SolutionBuild.LastBuildInfo;
                return new { status = "build_complete", errors = errors };
            }
            catch (Exception ex)
            {
                return new { error = $"Build failed: {ex.Message}" };
            }
        }

        /// <summary>
        /// 构建指定项目
        /// </summary>
        public async System.Threading.Tasks.Task<object> BuildProjectAsync(string name)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                var config = _dte.Solution.SolutionBuild.ActiveConfiguration.Name;
                _dte.Solution.SolutionBuild.BuildProject(config, name, true);
                int errors = _dte.Solution.SolutionBuild.LastBuildInfo;
                return new { status = "build_complete", project = name, errors = errors };
            }
            catch (Exception ex)
            {
                return new { error = $"Build project failed: {ex.Message}" };
            }
        }

        /// <summary>
        /// 清理解决方案
        /// </summary>
        public async System.Threading.Tasks.Task<object> CleanSolutionAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                _dte.Solution.SolutionBuild.Clean(true);
                return new { status = "clean_complete" };
            }
            catch (Exception ex)
            {
                return new { error = $"Clean failed: {ex.Message}" };
            }
        }

        /// <summary>
        /// 重新生成解决方案
        /// </summary>
        public async System.Threading.Tasks.Task<object> RebuildSolutionAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                _dte.Solution.SolutionBuild.Clean(true);
                _dte.Solution.SolutionBuild.Build(true);
                int errors = _dte.Solution.SolutionBuild.LastBuildInfo;
                return new { status = "rebuild_complete", errors = errors };
            }
            catch (Exception ex)
            {
                return new { error = $"Rebuild failed: {ex.Message}" };
            }
        }

        /// <summary>
        /// 获取/设置构建配置
        /// </summary>
        public async System.Threading.Tasks.Task<object> BuildConfigurationAsync(string configuration = null, string platform = null)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                var solBuild = _dte.Solution.SolutionBuild;
                var configs = new List<string>();
                var platforms = new List<string>();

                foreach (SolutionConfiguration sc in solBuild.SolutionConfigurations)
                {
                    string cfgName = sc.Name;
                    if (!configs.Contains(cfgName)) configs.Add(cfgName);
                    foreach (SolutionContext ctx in sc.SolutionContexts)
                    {
                        string platName = ctx.PlatformName;
                        if (!platforms.Contains(platName)) platforms.Add(platName);
                    }
                }

                // 设置配置
                if (!string.IsNullOrEmpty(configuration) || !string.IsNullOrEmpty(platform))
                {
                    foreach (SolutionConfiguration sc in solBuild.SolutionConfigurations)
                    {
                        bool cfgMatch = string.IsNullOrEmpty(configuration) || sc.Name == configuration;
                        if (cfgMatch)
                        {
                            sc.Activate();
                            break;
                        }
                    }
                }

                var activeConfig = solBuild.ActiveConfiguration;
                return new BuildConfigInfo
                {
                    Configuration = activeConfig?.Name ?? "",
                    Platform = "", // 平台需从 context 获取
                    AvailableConfigurations = configs,
                    AvailablePlatforms = platforms
                };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to get/set build configuration: {ex.Message}" };
            }
        }

        /// <summary>
        /// 获取构建错误
        /// </summary>
        public async System.Threading.Tasks.Task<object> GetBuildErrorsAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                var errors = new List<BuildErrorInfo>();
                var errorList = _dte.ToolWindows.ErrorList;
                var errorItems = errorList.ErrorItems;

                for (int i = 1; i <= errorItems.Count; i++)
                {
                    try
                    {
                        var item = errorItems.Item(i);
                        errors.Add(new BuildErrorInfo
                        {
                            Severity = item.ErrorLevel == vsBuildErrorLevel.vsBuildErrorLevelHigh ? "error" :
                                       item.ErrorLevel == vsBuildErrorLevel.vsBuildErrorLevelMedium ? "warning" : "message",
                            Description = item.Description,
                            File = item.FileName,
                            Line = item.Line,
                            Column = item.Column,
                            Project = item.Project
                        });
                    }
                    catch { }
                }

                return new { errors = errors, count = errors.Count };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to get build errors: {ex.Message}" };
            }
        }

        /// <summary>
        /// 获取错误列表（含IntelliSense等）
        /// </summary>
        public async System.Threading.Tasks.Task<object> GetErrorListAsync(string severity = "all")
        {
            // 与 GetBuildErrors 类似，但包含所有来源
            return await GetBuildErrorsAsync();
        }

        #endregion

        #region 文件操作（增强）

        /// <summary>
        /// 关闭文件
        /// </summary>
        public async System.Threading.Tasks.Task<object> CloseFileAsync(string path = null, bool save = true)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                Document doc = null;
                if (string.IsNullOrEmpty(path))
                {
                    doc = _dte.ActiveDocument;
                }
                else
                {
                    foreach (Document d in _dte.Documents)
                    {
                        if (string.Equals(d.FullName, path, StringComparison.OrdinalIgnoreCase))
                        {
                            doc = d;
                            break;
                        }
                    }
                }

                if (doc == null)
                    return new { error = "Document not found." };

                if (save)
                    doc.Save();
                doc.Close(save ? vsSaveChanges.vsSaveChangesYes : vsSaveChanges.vsSaveChangesNo);
                return new { status = "closed", file = doc.FullName };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to close file: {ex.Message}" };
            }
        }

        /// <summary>
        /// 读取文件内容
        /// </summary>
        public async System.Threading.Tasks.Task<object> ReadFileAsync(string path, int startLine = 0, int endLine = 0)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (!File.Exists(path))
            {
                return new { error = $"File not found: {path}" };
            }

            try
            {
                var lines = File.ReadAllLines(path);
                int total = lines.Length;

                if (startLine > 0 && endLine > 0)
                {
                    int start = Math.Max(0, startLine - 1);
                    int end = Math.Min(total, endLine);
                    var subset = new string[end - start];
                    Array.Copy(lines, start, subset, 0, end - start);
                    return new { content = string.Join("\n", subset), totalLines = total, startLine = startLine, endLine = end };
                }

                return new { content = string.Join("\n", lines), totalLines = total };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to read file: {ex.Message}" };
            }
        }

        /// <summary>
        /// 写入文件（覆盖全部内容）
        /// </summary>
        public async System.Threading.Tasks.Task<object> WriteFileAsync(string path, string content)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                File.WriteAllText(path, content, Encoding.UTF8);
                return new { status = "written", path = path };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to write file: {ex.Message}" };
            }
        }

        /// <summary>
        /// 编辑文件（替换指定文本）
        /// </summary>
        public async System.Threading.Tasks.Task<object> EditFileAsync(string path, string oldText, string newText)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (!File.Exists(path))
            {
                return new { error = $"File not found: {path}" };
            }

            try
            {
                string content = File.ReadAllText(path, Encoding.UTF8);
                if (!content.Contains(oldText))
                {
                    return new { error = "oldText not found in file." };
                }

                content = content.Replace(oldText, newText);
                File.WriteAllText(path, content, Encoding.UTF8);

                // 如果文件已在VS中打开，刷新
                try
                {
                    foreach (Document doc in _dte.Documents)
                    {
                        if (string.Equals(doc.FullName, path, StringComparison.OrdinalIgnoreCase))
                        {
                            // 重新加载
                            _dte.ItemOperations.OpenFile(path);
                            break;
                        }
                    }
                }
                catch { }

                return new { status = "edited", path = path };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to edit file: {ex.Message}" };
            }
        }

        /// <summary>
        /// 文件内搜索
        /// </summary>
        public async System.Threading.Tasks.Task<object> FindInFilesAsync(string query, string filePattern = "*.*",
            bool matchCase = false, bool useRegex = false, int maxResults = 100)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                // 使用文件系统搜索（更快，不阻塞VS UI）
                var results = new List<FindResultInfo>();
                string solutionDir = Path.GetDirectoryName(_dte.Solution.FullName);

                if (string.IsNullOrEmpty(solutionDir) || !Directory.Exists(solutionDir))
                {
                    return new { error = "Solution directory not found." };
                }

                var skipDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                    { "bin", "obj", ".vs", "packages", "node_modules", ".git" };

                SearchDirectory(solutionDir, query, filePattern, matchCase, useRegex, maxResults, results, skipDirs);

                return new
                {
                    query = query,
                    filePattern = filePattern,
                    matchCount = results.Count,
                    truncated = results.Count >= maxResults,
                    results = results
                };
            }
            catch (Exception ex)
            {
                return new { error = $"Search failed: {ex.Message}" };
            }
        }

        private void SearchDirectory(string dir, string query, string filePattern, bool matchCase,
            bool useRegex, int maxResults, List<FindResultInfo> results, HashSet<string> skipDirs)
        {
            if (results.Count >= maxResults) return;

            try
            {
                string dirName = Path.GetFileName(dir);
                if (skipDirs.Contains(dirName)) return;

                foreach (var file in Directory.GetFiles(dir, filePattern))
                {
                    if (results.Count >= maxResults) return;

                    try
                    {
                        var lines = File.ReadAllLines(file);
                        for (int i = 0; i < lines.Length && results.Count < maxResults; i++)
                        {
                            bool match = false;
                            if (useRegex)
                            {
                                var options = matchCase ? RegexOptions.None : RegexOptions.IgnoreCase;
                                match = Regex.IsMatch(lines[i], query, options);
                            }
                            else
                            {
                                var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                                match = lines[i].IndexOf(query, comparison) >= 0;
                            }

                            if (match)
                            {
                                // 使用相对路径
                                string relPath = file;
                                try
                                {
                                    string solDir = Path.GetDirectoryName(_dte.Solution.FullName);
                                    if (file.StartsWith(solDir, StringComparison.OrdinalIgnoreCase))
                                        relPath = file.Substring(solDir.Length + 1);
                                }
                                catch { }

                                results.Add(new FindResultInfo
                                {
                                    File = relPath,
                                    Line = i + 1,
                                    Text = lines[i].TrimStart()
                                });
                            }
                        }
                    }
                    catch { }
                }

                foreach (var subDir in Directory.GetDirectories(dir))
                {
                    if (results.Count >= maxResults) return;
                    SearchDirectory(subDir, query, filePattern, matchCase, useRegex, maxResults, results, skipDirs);
                }
            }
            catch { }
        }

        #endregion

        #region 调试增强

        /// <summary>
        /// F5 启动调试（使用启动项目）
        /// </summary>
        public async System.Threading.Tasks.Task<object> DebugStartAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_dte.Debugger.CurrentMode != dbgDebugMode.dbgDesignMode)
            {
                return new { error = "A debug session is already active." };
            }

            try
            {
                _dte.Debugger.Go(false);
                return new { status = "debugging_started" };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to start debugging: {ex.Message}" };
            }
        }

        /// <summary>
        /// Ctrl+F5 启动但不调试
        /// </summary>
        public async System.Threading.Tasks.Task<object> StartWithoutDebuggingAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                _dte.ExecuteCommand("Debug.StartWithoutDebugging");
                return new { status = "started_without_debugging" };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to start without debugging: {ex.Message}" };
            }
        }

        /// <summary>
        /// 中断执行（Break All）
        /// </summary>
        public async System.Threading.Tasks.Task<object> DebugBreakAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_dte.Debugger.CurrentMode != dbgDebugMode.dbgRunMode)
            {
                return new { error = "Debugger is not in run mode." };
            }

            try
            {
                _dte.Debugger.Break(false);
                return new { status = "broken" };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to break: {ex.Message}" };
            }
        }

        /// <summary>
        /// 获取调试器模式
        /// </summary>
        public async System.Threading.Tasks.Task<object> GetDebugModeAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            return new { mode = GetDebugModeString() };
        }

        /// <summary>
        /// 获取当前栈帧的局部变量
        /// </summary>
        public async System.Threading.Tasks.Task<object> GetLocalsAsync()
        {
            return await GetVariablesAsync("local");
        }

        #endregion

        #region 线程管理

        /// <summary>
        /// 获取所有线程
        /// </summary>
        public async System.Threading.Tasks.Task<object> GetThreadsAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_dte.Debugger.CurrentMode != dbgDebugMode.dbgBreakMode)
            {
                return new { error = "Debugger is not in break mode." };
            }

            try
            {
                var threads = new List<ThreadInfo>();
                var currentThread = _dte.Debugger.CurrentThread;

                foreach (EnvDTE.Thread t in _dte.Debugger.CurrentProgram.Threads)
                {
                    try
                    {
                        threads.Add(new ThreadInfo
                        {
                            Id = t.ID,
                            Name = t.Name ?? $"Thread {t.ID}",
                            IsFrozen = t.IsFrozen,
                            IsActive = (currentThread != null && t.ID == currentThread.ID),
                            Location = t.StackFrames?.Cast<EnvDTE.StackFrame>().FirstOrDefault()?.FunctionName ?? ""
                        });
                    }
                    catch { }
                }

                return new { threads = threads, count = threads.Count };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to get threads: {ex.Message}" };
            }
        }

        /// <summary>
        /// 切换活动线程
        /// </summary>
        public async System.Threading.Tasks.Task<object> SwitchThreadAsync(int threadId)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_dte.Debugger.CurrentMode != dbgDebugMode.dbgBreakMode)
            {
                return new { error = "Debugger is not in break mode." };
            }

            try
            {
                foreach (EnvDTE.Thread t in _dte.Debugger.CurrentProgram.Threads)
                {
                    if (t.ID == threadId)
                    {
                        _dte.Debugger.CurrentThread = t;
                        return new { status = "switched", threadId = threadId };
                    }
                }
                return new { error = $"Thread {threadId} not found." };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to switch thread: {ex.Message}" };
            }
        }

        /// <summary>
        /// 冻结/解冻线程
        /// </summary>
        public async System.Threading.Tasks.Task<object> SetThreadFrozenAsync(int threadId, bool frozen)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_dte.Debugger.CurrentMode != dbgDebugMode.dbgBreakMode)
            {
                return new { error = "Debugger is not in break mode." };
            }

            try
            {
                foreach (EnvDTE.Thread t in _dte.Debugger.CurrentProgram.Threads)
                {
                    if (t.ID == threadId)
                    {
                        if (frozen)
                            t.Freeze();
                        else
                            t.Thaw();
                        return new { status = frozen ? "frozen" : "thawed", threadId = threadId };
                    }
                }
                return new { error = $"Thread {threadId} not found." };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to freeze/thaw thread: {ex.Message}" };
            }
        }

        /// <summary>
        /// 获取指定线程的调用栈
        /// </summary>
        public async System.Threading.Tasks.Task<object> GetThreadCallStackAsync(int threadId)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_dte.Debugger.CurrentMode != dbgDebugMode.dbgBreakMode)
            {
                return new { error = "Debugger is not in break mode." };
            }

            try
            {
                foreach (EnvDTE.Thread t in _dte.Debugger.CurrentProgram.Threads)
                {
                    if (t.ID == threadId)
                    {
                        var frames = new List<StackFrameInfo>();
                        int index = 0;
                        foreach (EnvDTE.StackFrame frame in t.StackFrames)
                        {
                            string moduleName = "";
                            try { moduleName = frame.Module; } catch { }

                            frames.Add(new StackFrameInfo
                            {
                                Index = index++,
                                FunctionName = frame.FunctionName,
                                Module = moduleName
                            });
                            if (index >= 50) break;
                        }
                        return new { threadId = threadId, frames = frames, count = frames.Count };
                    }
                }
                return new { error = $"Thread {threadId} not found." };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to get thread callstack: {ex.Message}" };
            }
        }

        #endregion

        #region Watch 管理

        /// <summary>
        /// 添加 Watch 表达式
        /// </summary>
        public async System.Threading.Tasks.Task<object> WatchAddAsync(string expression)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (!_watchExpressions.Contains(expression))
            {
                _watchExpressions.Add(expression);
            }

            // 尝试求值
            string value = "";
            string type = "";
            if (_dte.Debugger.CurrentMode == dbgDebugMode.dbgBreakMode)
            {
                try
                {
                    var expr = _dte.Debugger.GetExpression(expression, true, 500);
                    value = expr.Value;
                    type = expr.Type;
                }
                catch { value = "<unable to evaluate>"; }
            }

            return new WatchInfo
            {
                Index = _watchExpressions.IndexOf(expression),
                Expression = expression,
                Value = value,
                Type = type
            };
        }

        /// <summary>
        /// 移除 Watch 表达式
        /// </summary>
        public async System.Threading.Tasks.Task<object> WatchRemoveAsync(string expression = null, int index = -1)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (!string.IsNullOrEmpty(expression))
            {
                if (_watchExpressions.Remove(expression))
                    return new { status = "removed", expression = expression };
                return new { error = $"Watch expression not found: {expression}" };
            }
            else if (index >= 0 && index < _watchExpressions.Count)
            {
                string removed = _watchExpressions[index];
                _watchExpressions.RemoveAt(index);
                return new { status = "removed", expression = removed };
            }

            return new { error = "Must provide expression or valid index." };
        }

        /// <summary>
        /// 列出所有 Watch 表达式及当前值
        /// </summary>
        public async System.Threading.Tasks.Task<object> WatchListAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            var watches = new List<WatchInfo>();
            bool inBreak = _dte.Debugger.CurrentMode == dbgDebugMode.dbgBreakMode;

            for (int i = 0; i < _watchExpressions.Count; i++)
            {
                string value = "";
                string type = "";
                if (inBreak)
                {
                    try
                    {
                        var expr = _dte.Debugger.GetExpression(_watchExpressions[i], true, 500);
                        value = expr.Value;
                        type = expr.Type;
                    }
                    catch { value = "<unable to evaluate>"; }
                }

                watches.Add(new WatchInfo
                {
                    Index = i,
                    Expression = _watchExpressions[i],
                    Value = value,
                    Type = type
                });
            }

            return new { watches = watches, count = watches.Count };
        }

        #endregion

        #region 进程管理（增强）

        /// <summary>
        /// 列出正在调试的进程
        /// </summary>
        public async System.Threading.Tasks.Task<object> ListDebuggedProcessesAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            var procs = new List<DebuggedProcessInfo>();
            try
            {
                foreach (Process2 proc in _dte.Debugger.DebuggedProcesses)
                {
                    procs.Add(new DebuggedProcessInfo
                    {
                        ProcessId = proc.ProcessID,
                        Name = proc.Name
                    });
                }
            }
            catch { }

            return new { processes = procs, count = procs.Count };
        }

        /// <summary>
        /// 终止进程
        /// </summary>
        public async System.Threading.Tasks.Task<object> TerminateProcessAsync(int processId)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                foreach (Process2 proc in _dte.Debugger.DebuggedProcesses)
                {
                    if (proc.ProcessID == processId)
                    {
                        proc.Terminate(false);
                        return new { status = "terminated", processId = processId };
                    }
                }
                return new { error = $"Process {processId} not found in debugged processes." };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to terminate process: {ex.Message}" };
            }
        }

        #endregion

        #region 即时窗口/高级调试

        /// <summary>
        /// 即时窗口执行（有副作用）
        /// </summary>
        public async System.Threading.Tasks.Task<object> ImmediateExecuteAsync(string expression, int timeout = 5000)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_dte.Debugger.CurrentMode != dbgDebugMode.dbgBreakMode)
            {
                return new { error = "Debugger is not in break mode." };
            }

            try
            {
                // GetExpression 第二个参数为 false 表示允许副作用
                var expr = _dte.Debugger.GetExpression(expression, false, timeout);
                return new EvaluationResult
                {
                    Expression = expression,
                    Value = expr.Value,
                    Type = expr.Type,
                    IsValid = expr.IsValidValue
                };
            }
            catch (Exception ex)
            {
                return new { error = $"Immediate execute failed: {ex.Message}" };
            }
        }

        /// <summary>
        /// 获取加载的模块列表
        /// </summary>
        public async System.Threading.Tasks.Task<object> ListModulesAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_dte.Debugger.CurrentMode == dbgDebugMode.dbgDesignMode)
            {
                return new { error = "No active debug session." };
            }

            try
            {
                var modules = new HashSet<string>();
                var result = new List<ModuleInfo>();

                // 从所有线程的栈帧收集模块
                foreach (EnvDTE.Thread t in _dte.Debugger.CurrentProgram.Threads)
                {
                    try
                    {
                        foreach (EnvDTE.StackFrame frame in t.StackFrames)
                        {
                            try
                            {
                                string mod = frame.Module;
                                if (!string.IsNullOrEmpty(mod) && !modules.Contains(mod))
                                {
                                    modules.Add(mod);
                                    result.Add(new ModuleInfo { Name = mod, Path = "" });
                                }
                            }
                            catch { }
                        }
                    }
                    catch { }
                }

                return new { modules = result, count = result.Count };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to list modules: {ex.Message}" };
            }
        }

        /// <summary>
        /// 获取寄存器列表
        /// </summary>
        public async System.Threading.Tasks.Task<object> ListRegistersAsync(string architecture = "x64")
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_dte.Debugger.CurrentMode != dbgDebugMode.dbgBreakMode)
            {
                return new { error = "Debugger is not in break mode." };
            }

            try
            {
                var registers = new Dictionary<string, string>();
                string[] regNames;

                if (architecture == "x86")
                {
                    regNames = new[] { "eax", "ebx", "ecx", "edx", "esi", "edi", "esp", "ebp", "eip", "efl" };
                }
                else
                {
                    regNames = new[] { "rax", "rbx", "rcx", "rdx", "rsi", "rdi", "rsp", "rbp", "rip",
                                       "r8", "r9", "r10", "r11", "r12", "r13", "r14", "r15", "efl" };
                }

                foreach (var name in regNames)
                {
                    try
                    {
                        var expr = _dte.Debugger.GetExpression($"@{name}", true, 100);
                        if (expr.IsValidValue)
                        {
                            registers[name] = expr.Value;
                        }
                    }
                    catch { }
                }

                return new { registers = registers, architecture = architecture };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to list registers: {ex.Message}" };
            }
        }

        /// <summary>
        /// 获取指定寄存器值
        /// </summary>
        public async System.Threading.Tasks.Task<object> GetRegisterAsync(string name)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_dte.Debugger.CurrentMode != dbgDebugMode.dbgBreakMode)
            {
                return new { error = "Debugger is not in break mode." };
            }

            try
            {
                var expr = _dte.Debugger.GetExpression($"@{name}", true, 100);
                return new { name = name, value = expr.Value, isValid = expr.IsValidValue };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to get register: {ex.Message}" };
            }
        }

        /// <summary>
        /// 读取内存
        /// </summary>
        public async System.Threading.Tasks.Task<object> ReadMemoryAsync(string address = null, string variable = null, int count = 64)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_dte.Debugger.CurrentMode != dbgDebugMode.dbgBreakMode)
            {
                return new { error = "Debugger is not in break mode." };
            }

            try
            {
                string addrExpr = address;
                if (!string.IsNullOrEmpty(variable))
                {
                    addrExpr = $"&({variable})";
                }

                if (string.IsNullOrEmpty(addrExpr))
                {
                    return new { error = "Must provide 'address' or 'variable'." };
                }

                // 获取地址值
                var addrResult = _dte.Debugger.GetExpression(addrExpr, true, 500);
                if (!addrResult.IsValidValue)
                {
                    return new { error = $"Invalid address expression: {addrExpr}" };
                }

                // 读取内存字节
                count = Math.Min(count, 1024);
                var bytes = new StringBuilder();
                var ascii = new StringBuilder();

                for (int i = 0; i < count; i++)
                {
                    var byteExpr = _dte.Debugger.GetExpression($"*((unsigned char*){addrExpr} + {i})", true, 100);
                    if (byteExpr.IsValidValue)
                    {
                        // 尝试解析值
                        string val = byteExpr.Value.Trim();
                        int byteVal = 0;
                        if (val.StartsWith("0x") || val.StartsWith("0X"))
                            byteVal = Convert.ToInt32(val, 16);
                        else
                            int.TryParse(val, out byteVal);

                        bytes.AppendFormat("{0:X2} ", byteVal);
                        ascii.Append(byteVal >= 32 && byteVal < 127 ? (char)byteVal : '.');
                    }
                    else
                    {
                        break;
                    }
                }

                return new MemoryReadResult
                {
                    Address = addrResult.Value,
                    Bytes = bytes.ToString().TrimEnd(),
                    Ascii = ascii.ToString(),
                    Count = count
                };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to read memory: {ex.Message}" };
            }
        }

        #endregion

        #region 异常设置

        /// <summary>
        /// 获取异常中断设置
        /// </summary>
        public async System.Threading.Tasks.Task<object> GetExceptionSettingsAsync(string group = null)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                // DTE Debugger 在 VS 2019 中没有 ExceptionGroups 属性
                // 使用 ExecuteCommand 打开异常设置对话框
                _dte.ExecuteCommand("Debug.Exceptions");
                return new { status = "exception_settings_opened", note = "Use VS Exception Settings dialog to view/modify settings." };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to get exception settings: {ex.Message}" };
            }
        }

        /// <summary>
        /// 设置异常中断
        /// </summary>
        public async System.Threading.Tasks.Task<object> SetExceptionSettingsAsync(string exceptionName, bool breakWhenThrown)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                string cmd = breakWhenThrown
                    ? $"Debug.SetBreakOnException {exceptionName}"
                    : $"Debug.RemoveBreakOnException {exceptionName}";
                _dte.ExecuteCommand("Debug.Exceptions");
                // DTE 没有直接的 API 设置单个异常，返回提示
                return new { status = "exception_settings_opened", exceptionName = exceptionName, note = "Use VS Exception Settings dialog." };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to set exception: {ex.Message}" };
            }
        }

        #endregion

        #region 并行调试

        /// <summary>
        /// 并行堆栈（所有线程调用栈树视图）
        /// </summary>
        public async System.Threading.Tasks.Task<object> ParallelStacksAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_dte.Debugger.CurrentMode != dbgDebugMode.dbgBreakMode)
            {
                return new { error = "Debugger is not in break mode." };
            }

            try
            {
                var threadStacks = new List<object>();

                foreach (EnvDTE.Thread t in _dte.Debugger.CurrentProgram.Threads)
                {
                    try
                    {
                        var frames = new List<string>();
                        foreach (EnvDTE.StackFrame frame in t.StackFrames)
                        {
                            frames.Add(frame.FunctionName);
                            if (frames.Count >= 20) break;
                        }

                        threadStacks.Add(new
                        {
                            threadId = t.ID,
                            name = t.Name ?? $"Thread {t.ID}",
                            frames = frames
                        });
                    }
                    catch { }
                }

                return new { threads = threadStacks, count = threadStacks.Count };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to get parallel stacks: {ex.Message}" };
            }
        }

        /// <summary>
        /// 并行 Watch（在所有线程上求值表达式）
        /// </summary>
        public async System.Threading.Tasks.Task<object> ParallelWatchAsync(string expression)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_dte.Debugger.CurrentMode != dbgDebugMode.dbgBreakMode)
            {
                return new { error = "Debugger is not in break mode." };
            }

            try
            {
                var originalThread = _dte.Debugger.CurrentThread;
                var results = new List<object>();

                foreach (EnvDTE.Thread t in _dte.Debugger.CurrentProgram.Threads)
                {
                    try
                    {
                        _dte.Debugger.CurrentThread = t;
                        var expr = _dte.Debugger.GetExpression(expression, true, 200);
                        results.Add(new
                        {
                            threadId = t.ID,
                            threadName = t.Name ?? $"Thread {t.ID}",
                            value = expr.Value,
                            type = expr.Type,
                            isValid = expr.IsValidValue
                        });
                    }
                    catch (Exception ex)
                    {
                        results.Add(new
                        {
                            threadId = t.ID,
                            threadName = t.Name ?? $"Thread {t.ID}",
                            value = ex.Message,
                            type = "error",
                            isValid = false
                        });
                    }
                }

                // 恢复原线程
                try { _dte.Debugger.CurrentThread = originalThread; } catch { }

                return new { expression = expression, results = results, count = results.Count };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to parallel watch: {ex.Message}" };
            }
        }

        #endregion

        #region Output 窗口

        /// <summary>
        /// 向Output窗口写入
        /// </summary>
        public async System.Threading.Tasks.Task<object> OutputWriteAsync(string text, string pane = "VSDebugRemote")
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                var outputWindow = _dte.ToolWindows.OutputWindow;
                OutputWindowPane targetPane = null;

                foreach (OutputWindowPane p in outputWindow.OutputWindowPanes)
                {
                    if (p.Name == pane)
                    {
                        targetPane = p;
                        break;
                    }
                }

                if (targetPane == null)
                {
                    targetPane = outputWindow.OutputWindowPanes.Add(pane);
                }

                targetPane.OutputString(text + "\n");
                return new { status = "written", pane = pane };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to write output: {ex.Message}" };
            }
        }

        /// <summary>
        /// 读取Output窗口内容
        /// </summary>
        public async System.Threading.Tasks.Task<object> OutputReadAsync(string pane = null, int tail = 200, string pattern = null)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                var outputWindow = _dte.ToolWindows.OutputWindow;

                if (string.IsNullOrEmpty(pane))
                {
                    // 列出所有pane
                    var panes = new List<string>();
                    foreach (OutputWindowPane p in outputWindow.OutputWindowPanes)
                    {
                        panes.Add(p.Name);
                    }
                    return new { panes = panes };
                }

                OutputWindowPane targetPane = null;
                foreach (OutputWindowPane p in outputWindow.OutputWindowPanes)
                {
                    if (string.Equals(p.Name, pane, StringComparison.OrdinalIgnoreCase))
                    {
                        targetPane = p;
                        break;
                    }
                }

                if (targetPane == null)
                {
                    return new { error = $"Pane not found: {pane}" };
                }

                var textDoc = targetPane.TextDocument;
                var editPoint = textDoc.StartPoint.CreateEditPoint();
                string content = editPoint.GetText(textDoc.EndPoint);

                // 处理 tail 和 pattern
                var lines = content.Split('\n');
                if (!string.IsNullOrEmpty(pattern))
                {
                    lines = lines.Where(l => Regex.IsMatch(l, pattern, RegexOptions.IgnoreCase)).ToArray();
                }

                if (tail > 0 && lines.Length > tail)
                {
                    lines = lines.Skip(lines.Length - tail).ToArray();
                }

                return new OutputPaneInfo
                {
                    Name = pane,
                    Content = string.Join("\n", lines)
                };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to read output: {ex.Message}" };
            }
        }

        /// <summary>
        /// 清空Output窗口内容
        /// </summary>
        public async System.Threading.Tasks.Task<object> OutputClearAsync(string pane)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                var outputWindow = _dte.ToolWindows.OutputWindow;

                foreach (OutputWindowPane p in outputWindow.OutputWindowPanes)
                {
                    if (string.Equals(p.Name, pane, StringComparison.OrdinalIgnoreCase))
                    {
                        p.Clear();
                        return new { status = "cleared", pane = pane };
                    }
                }

                return new { error = $"Pane not found: {pane}" };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to clear output: {ex.Message}" };
            }
        }

        #endregion

        #region 代码导航

        /// <summary>
        /// 跳转到定义
        /// </summary>
        public async System.Threading.Tasks.Task<object> GotoDefinitionAsync(string path, int line, int column)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                // 打开文件并定位
                _dte.ItemOperations.OpenFile(path, EnvDTE.Constants.vsViewKindTextView);
                var selection = (TextSelection)_dte.ActiveDocument.Selection;
                selection.MoveToLineAndOffset(line, column);

                // 执行Go To Definition
                _dte.ExecuteCommand("Edit.GoToDefinition");

                // 等待导航完成
                await System.Threading.Tasks.Task.Delay(500);
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                // 返回新位置
                var doc = _dte.ActiveDocument;
                var sel = (TextSelection)doc.Selection;

                return new
                {
                    status = "navigated",
                    file = doc.FullName,
                    line = sel.CurrentLine,
                    column = sel.CurrentColumn
                };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to go to definition: {ex.Message}" };
            }
        }

        /// <summary>
        /// 查找所有引用
        /// </summary>
        public async System.Threading.Tasks.Task<object> FindReferencesAsync(string path, int line, int column)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                _dte.ItemOperations.OpenFile(path, EnvDTE.Constants.vsViewKindTextView);
                var selection = (TextSelection)_dte.ActiveDocument.Selection;
                selection.MoveToLineAndOffset(line, column);

                _dte.ExecuteCommand("Edit.FindAllReferences");

                return new { status = "find_references_started", file = path, line = line, column = column };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to find references: {ex.Message}" };
            }
        }

        /// <summary>
        /// 跳转到实现
        /// </summary>
        public async System.Threading.Tasks.Task<object> GotoImplementationAsync(string path, int line, int column)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                _dte.ItemOperations.OpenFile(path, EnvDTE.Constants.vsViewKindTextView);
                var selection = (TextSelection)_dte.ActiveDocument.Selection;
                selection.MoveToLineAndOffset(line, column);

                _dte.ExecuteCommand("Edit.GoToImplementation");

                await System.Threading.Tasks.Task.Delay(500);
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                var doc = _dte.ActiveDocument;
                var sel = (TextSelection)doc.Selection;

                return new
                {
                    status = "navigated",
                    file = doc.FullName,
                    line = sel.CurrentLine,
                    column = sel.CurrentColumn
                };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to go to implementation: {ex.Message}" };
            }
        }

        #endregion

        #region 断点增强

        /// <summary>
        /// 设置断点（支持文件+行号或函数名，支持条件和命中次数）
        /// </summary>
        public async System.Threading.Tasks.Task<object> SetBreakpointAsync(string file = null, int line = 0,
            string functionName = null, string condition = null, int hitCount = 0, string hitCountType = null)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                // 确定条件类型
                dbgBreakpointConditionType condType = dbgBreakpointConditionType.dbgBreakpointConditionTypeWhenTrue;
                string condValue = condition ?? "";

                // 确定命中次数类型
                dbgHitCountType hcType = dbgHitCountType.dbgHitCountTypeNone;
                if (hitCount > 0)
                {
                    switch (hitCountType?.ToLowerInvariant())
                    {
                        case "equal": hcType = dbgHitCountType.dbgHitCountTypeEqual; break;
                        case "greaterorequal": hcType = dbgHitCountType.dbgHitCountTypeGreaterOrEqual; break;
                        case "multiple": hcType = dbgHitCountType.dbgHitCountTypeMultiple; break;
                        default: hcType = dbgHitCountType.dbgHitCountTypeEqual; break;
                    }
                }

                if (!string.IsNullOrEmpty(functionName))
                {
                    // 函数断点
                    _dte.Debugger.Breakpoints.Add(functionName, "", 0, 0,
                        condValue, condType, "", "", 0, "", hitCount, hcType);
                }
                else if (!string.IsNullOrEmpty(file) && line > 0)
                {
                    // 位置断点 - 使用完整参数的 Add 重载
                    _dte.Debugger.Breakpoints.Add("", file, line, 0,
                        condValue, condType, "", "", 0, "", hitCount, hcType);
                }
                else
                {
                    return new { error = "Must provide file+line or functionName." };
                }

                return new BreakpointInfo
                {
                    File = file ?? "",
                    Line = line,
                    Enabled = true,
                    FunctionName = functionName,
                    Condition = condition
                };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to set breakpoint: {ex.Message}" };
            }
        }

        /// <summary>
        /// 启用/禁用断点
        /// </summary>
        public async System.Threading.Tasks.Task<object> EnableBreakpointAsync(string file, int line, bool enabled)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                var breakpoints = _dte.Debugger.Breakpoints;
                bool found = false;

                foreach (Breakpoint bp in breakpoints)
                {
                    if (string.Equals(bp.File, file, StringComparison.OrdinalIgnoreCase) && bp.FileLine == line)
                    {
                        bp.Enabled = enabled;
                        found = true;
                    }
                }

                if (!found)
                    return new { error = $"Breakpoint not found at {file}:{line}" };

                return new { status = enabled ? "enabled" : "disabled", file = file, line = line };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to enable/disable breakpoint: {ex.Message}" };
            }
        }

        #endregion

        #region 调试属性（Get/Set）

        /// <summary>
        /// 获取项目的调试属性
        /// 支持C++项目(VCProject)和C#项目的常见调试属性
        /// </summary>
        public async System.Threading.Tasks.Task<object> GetDebugPropertiesAsync(string projectName = null)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                Project project = null;

                if (!string.IsNullOrEmpty(projectName))
                {
                    project = FindProjectByName(_dte.Solution.Projects, projectName);
                    if (project == null)
                        return new { error = $"Project not found: {projectName}" };
                }
                else
                {
                    project = GetStartupProject();
                    if (project == null)
                        return new { error = "No startup project found." };
                }

                var config = project.ConfigurationManager?.ActiveConfiguration;
                if (config == null)
                    return new { error = $"No active configuration for project: {project.Name}" };

                var properties = new Dictionary<string, string>();
                var props = config.Properties;

                // 常见调试属性名列表（C++/C#混合）
                string[] debugPropertyNames = new[]
                {
                    // C++ 项目属性
                    "LocalDebuggerCommand",
                    "LocalDebuggerCommandArguments",
                    "LocalDebuggerWorkingDirectory",
                    "LocalDebuggerEnvironment",
                    "LocalDebuggerAttach",
                    "LocalDebuggerDebuggerType",
                    "LocalDebuggerMergeEnvironment",
                    "LocalDebuggerSQLDebugging",
                    "RemoteDebuggerCommand",
                    "RemoteDebuggerCommandArguments",
                    "RemoteDebuggerWorkingDirectory",
                    "RemoteDebuggerServerName",
                    "RemoteDebuggerConnection",
                    "RemoteDebuggerDebuggerType",
                    "DebuggerFlavor",
                    // C# 项目属性
                    "StartAction",
                    "StartProgram",
                    "StartArguments",
                    "StartWorkingDirectory",
                    "StartURL",
                    "StartPage",
                    "EnableUnmanagedDebugging",
                    "EnableSQLServerDebugging",
                    "RemoteDebugEnabled",
                    "RemoteDebugMachine",
                    "UseVSHostingProcess"
                };

                foreach (var propName in debugPropertyNames)
                {
                    try
                    {
                        var prop = props.Item(propName);
                        if (prop != null && prop.Value != null)
                        {
                            properties[propName] = prop.Value.ToString();
                        }
                    }
                    catch { /* 属性不存在，跳过 */ }
                }

                // 也尝试从项目级属性获取
                if (project.Properties != null)
                {
                    string[] projectProps = new[]
                    {
                        "FullPath",
                        "OutputType",
                        "OutputFileName",
                        "AssemblyName",
                        "DefaultNamespace",
                        "TargetFrameworkMoniker"
                    };

                    foreach (var propName in projectProps)
                    {
                        try
                        {
                            var prop = project.Properties.Item(propName);
                            if (prop != null && prop.Value != null)
                            {
                                properties[$"Project.{propName}"] = prop.Value.ToString();
                            }
                        }
                        catch { }
                    }
                }

                return new
                {
                    project = project.Name,
                    configuration = config.ConfigurationName,
                    platform = config.PlatformName,
                    properties = properties,
                    count = properties.Count
                };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to get debug properties: {ex.Message}" };
            }
        }

        /// <summary>
        /// 设置项目的调试属性
        /// </summary>
        public async System.Threading.Tasks.Task<object> SetDebugPropertyAsync(string propertyName, string value, string projectName = null)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                Project project = null;

                if (!string.IsNullOrEmpty(projectName))
                {
                    foreach (Project p in _dte.Solution.Projects)
                    {
                        if (string.Equals(p.Name, projectName, StringComparison.OrdinalIgnoreCase))
                        {
                            project = p;
                            break;
                        }
                    }
                    if (project == null)
                        return new { error = $"Project not found: {projectName}" };
                }
                else
                {
                    project = GetStartupProject();
                    if (project == null)
                        return new { error = "No startup project found." };
                }

                var config = project.ConfigurationManager?.ActiveConfiguration;
                if (config == null)
                    return new { error = $"No active configuration for project: {project.Name}" };

                // 先尝试在配置属性中设置
                bool set = false;
                try
                {
                    var prop = config.Properties.Item(propertyName);
                    if (prop != null)
                    {
                        prop.Value = value;
                        set = true;
                    }
                }
                catch { }

                // 如果配置属性中没找到，尝试项目属性
                if (!set)
                {
                    try
                    {
                        var prop = project.Properties.Item(propertyName);
                        if (prop != null)
                        {
                            prop.Value = value;
                            set = true;
                        }
                    }
                    catch { }
                }

                if (!set)
                {
                    return new { error = $"Property '{propertyName}' not found or cannot be set." };
                }

                return new
                {
                    status = "set",
                    project = project.Name,
                    property = propertyName,
                    value = value
                };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to set debug property: {ex.Message}" };
            }
        }

        /// <summary>
        /// 批量设置调试属性
        /// </summary>
        public async System.Threading.Tasks.Task<object> SetDebugPropertiesAsync(Dictionary<string, string> properties, string projectName = null)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                Project project = null;

                if (!string.IsNullOrEmpty(projectName))
                {
                    foreach (Project p in _dte.Solution.Projects)
                    {
                        if (string.Equals(p.Name, projectName, StringComparison.OrdinalIgnoreCase))
                        {
                            project = p;
                            break;
                        }
                    }
                    if (project == null)
                        return new { error = $"Project not found: {projectName}" };
                }
                else
                {
                    project = GetStartupProject();
                    if (project == null)
                        return new { error = "No startup project found." };
                }

                var config = project.ConfigurationManager?.ActiveConfiguration;
                if (config == null)
                    return new { error = $"No active configuration for project: {project.Name}" };

                var results = new Dictionary<string, string>();

                foreach (var kvp in properties)
                {
                    bool set = false;

                    // 先尝试配置属性
                    try
                    {
                        var prop = config.Properties.Item(kvp.Key);
                        if (prop != null)
                        {
                            prop.Value = kvp.Value;
                            set = true;
                        }
                    }
                    catch { }

                    // 再尝试项目属性
                    if (!set)
                    {
                        try
                        {
                            var prop = project.Properties.Item(kvp.Key);
                            if (prop != null)
                            {
                                prop.Value = kvp.Value;
                                set = true;
                            }
                        }
                        catch { }
                    }

                    results[kvp.Key] = set ? "ok" : "failed";
                }

                return new
                {
                    status = "batch_set",
                    project = project.Name,
                    results = results
                };
            }
            catch (Exception ex)
            {
                return new { error = $"Failed to batch set properties: {ex.Message}" };
            }
        }

        #endregion

        #region 内部辅助方法

        private string GetDebugModeString()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            switch (_dte.Debugger.CurrentMode)
            {
                case dbgDebugMode.dbgDesignMode: return "Design";
                case dbgDebugMode.dbgRunMode: return "Running";
                case dbgDebugMode.dbgBreakMode: return "Break";
                default: return "Unknown";
            }
        }

        private SolutionInfo GetSolutionInfoInternal()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var sol = _dte.Solution;
            if (sol == null || !sol.IsOpen)
            {
                return new SolutionInfo { IsOpen = false };
            }

            var info = new SolutionInfo
            {
                FullName = sol.FullName,
                FileName = Path.GetFileName(sol.FullName),
                IsOpen = true,
            };

            try
            {
                foreach (Project p in sol.Projects)
                {
                    try
                    {
                        info.Projects.Add(new ProjectBasicInfo
                        {
                            Name = p.Name,
                            FullName = p.FullName,
                            Kind = p.Kind
                        });
                    }
                    catch { }
                }
                info.ProjectCount = info.Projects.Count;
            }
            catch { }

            return info;
        }

        private ActiveDocumentInfo GetActiveDocumentInternal()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                var doc = _dte.ActiveDocument;
                if (doc == null) return null;

                var sel = doc.Selection as TextSelection;
                return new ActiveDocumentInfo
                {
                    Path = doc.FullName,
                    Language = doc.Language,
                    Line = sel?.CurrentLine ?? 0,
                    Column = sel?.CurrentColumn ?? 0,
                    IsDirty = !doc.Saved
                };
            }
            catch
            {
                return null;
            }
        }

        #endregion

        public void Dispose()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_debuggerEvents != null)
            {
                _debuggerEvents.OnEnterBreakMode -= OnEnterBreakMode;
                _debuggerEvents.OnEnterRunMode -= OnEnterRunMode;
                _debuggerEvents.OnEnterDesignMode -= OnEnterDesignMode;
                _debuggerEvents.OnExceptionNotHandled -= OnExceptionNotHandled;
            }
        }
    }
}
