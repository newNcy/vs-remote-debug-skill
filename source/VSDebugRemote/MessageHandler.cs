using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using VSDebugRemote.Models;

namespace VSDebugRemote
{
    /// <summary>
    /// WebSocket消息路由和处理
    /// 将JSON请求分发到对应的DebugOperations方法
    /// </summary>
    public class MessageHandler
    {
        private readonly DebugOperations _debugOps;

        public MessageHandler(DebugOperations debugOps)
        {
            _debugOps = debugOps;
        }

        /// <summary>
        /// 处理收到的WebSocket消息，返回JSON响应
        /// </summary>
        public async Task<string> HandleMessageAsync(string message)
        {
            DebugRequest request;

            try
            {
                request = JsonConvert.DeserializeObject<DebugRequest>(message);
                if (request == null || string.IsNullOrEmpty(request.Method))
                {
                    return SerializeResponse(null, false, null, "Invalid request: missing 'method' field.");
                }
            }
            catch (JsonException ex)
            {
                return SerializeResponse(null, false, null, $"Invalid JSON: {ex.Message}");
            }

            try
            {
                object result = await DispatchAsync(request);
                return SerializeResponse(request.Id, true, result, null);
            }
            catch (Exception ex)
            {
                return SerializeResponse(request.Id, false, null, ex.Message);
            }
        }

        private async Task<object> DispatchAsync(DebugRequest request)
        {
            switch (request.Method.ToLowerInvariant())
            {
                // === 原有方法 ===
                case "start_debugging":
                    return await _debugOps.StartDebuggingAsync(
                        GetParam<string>(request, "fileFullPath", required: true),
                        GetParam<string>(request, "workingDirectory", required: true),
                        GetParam<string>(request, "testName"),
                        GetParam<string>(request, "configurationName")
                    );

                case "stop_debugging":
                    return await _debugOps.StopDebuggingAsync();

                case "restart_debugging":
                    return await _debugOps.RestartDebuggingAsync();

                case "step_over":
                    return await _debugOps.StepOverAsync();

                case "step_into":
                    return await _debugOps.StepIntoAsync();

                case "step_out":
                    return await _debugOps.StepOutAsync();

                case "continue_execution":
                    return await _debugOps.ContinueExecutionAsync();

                case "add_breakpoint":
                    return await _debugOps.AddBreakpointAsync(
                        GetParam<string>(request, "fileFullPath", required: true),
                        GetParam<string>(request, "lineContent", required: true)
                    );

                case "remove_breakpoint":
                    return await _debugOps.RemoveBreakpointAsync(
                        GetParam<string>(request, "fileFullPath", required: true),
                        GetParam<int>(request, "line", required: true)
                    );

                case "clear_all_breakpoints":
                    return await _debugOps.ClearAllBreakpointsAsync();

                case "list_breakpoints":
                    return await _debugOps.ListBreakpointsAsync();

                case "get_variables_values":
                    return await _debugOps.GetVariablesAsync(
                        GetParam<string>(request, "scope") ?? "local"
                    );

                case "evaluate_expression":
                    return await _debugOps.EvaluateExpressionAsync(
                        GetParam<string>(request, "expression", required: true)
                    );

                case "get_session_info":
                    return await _debugOps.GetSessionInfoAsync();

                case "get_call_stack":
                    return await _debugOps.GetCallStackAsync();

                case "open_file":
                    return await _debugOps.OpenFileAsync(
                        GetParam<string>(request, "fileFullPath", required: true),
                        GetParam<int>(request, "line")
                    );

                case "attach_to_process":
                    return await _debugOps.AttachToProcessAsync(
                        GetParam<int>(request, "pid"),
                        GetParam<string>(request, "processName")
                    );

                case "list_processes":
                    return await _debugOps.ListProcessesAsync(
                        GetParam<string>(request, "filter")
                    );

                case "detach_process":
                    return await _debugOps.DetachProcessAsync(
                        GetParam<int>(request, "pid")
                    );

                // === VS状态和解决方案 ===
                case "get_status":
                    return await _debugOps.GetStatusAsync();

                case "solution_info":
                    return await _debugOps.GetSolutionInfoAsync();

                case "solution_open":
                    return await _debugOps.OpenSolutionAsync(
                        GetParam<string>(request, "path", required: true)
                    );

                case "solution_close":
                    return await _debugOps.CloseSolutionAsync(
                        GetParam<bool>(request, "save")
                    );

                case "project_list":
                    return await _debugOps.ListProjectsAsync();

                case "project_info":
                    return await _debugOps.GetProjectInfoAsync(
                        GetParam<string>(request, "name", required: true)
                    );

                case "get_active_document":
                    return await _debugOps.GetActiveDocumentAsync();

                // === 构建 ===
                case "build_solution":
                    return await _debugOps.BuildSolutionAsync();

                case "build_project":
                    return await _debugOps.BuildProjectAsync(
                        GetParam<string>(request, "name", required: true)
                    );

                case "clean":
                    return await _debugOps.CleanSolutionAsync();

                case "rebuild":
                    return await _debugOps.RebuildSolutionAsync();

                case "build_configuration":
                    return await _debugOps.BuildConfigurationAsync(
                        GetParam<string>(request, "configuration"),
                        GetParam<string>(request, "platform")
                    );

                case "get_build_errors":
                    return await _debugOps.GetBuildErrorsAsync();

                case "error_list_get":
                    return await _debugOps.GetErrorListAsync(
                        GetParam<string>(request, "severity") ?? "all"
                    );

                // === 文件操作 ===
                case "file_close":
                    return await _debugOps.CloseFileAsync(
                        GetParam<string>(request, "path"),
                        GetParam<bool>(request, "save")
                    );

                case "file_read":
                    return await _debugOps.ReadFileAsync(
                        GetParam<string>(request, "path", required: true),
                        GetParam<int>(request, "startLine"),
                        GetParam<int>(request, "endLine")
                    );

                case "file_write":
                    return await _debugOps.WriteFileAsync(
                        GetParam<string>(request, "path", required: true),
                        GetParam<string>(request, "content", required: true)
                    );

                case "file_edit":
                    return await _debugOps.EditFileAsync(
                        GetParam<string>(request, "path", required: true),
                        GetParam<string>(request, "oldText", required: true),
                        GetParam<string>(request, "newText", required: true)
                    );

                case "find_in_files":
                    return await _debugOps.FindInFilesAsync(
                        GetParam<string>(request, "query", required: true),
                        GetParam<string>(request, "filePattern") ?? "*.cs",
                        GetParam<bool>(request, "matchCase"),
                        GetParam<bool>(request, "useRegex"),
                        GetParam<int>(request, "maxResults") > 0 ? GetParam<int>(request, "maxResults") : 100
                    );

                // === 调试增强 ===
                case "debug_start":
                    return await _debugOps.DebugStartAsync();

                case "debug_start_without_debugging":
                    return await _debugOps.StartWithoutDebuggingAsync();

                case "debug_break":
                    return await _debugOps.DebugBreakAsync();

                case "debug_get_mode":
                    return await _debugOps.GetDebugModeAsync();

                case "debug_get_locals":
                    return await _debugOps.GetLocalsAsync();

                // === 线程管理 ===
                case "debug_get_threads":
                    return await _debugOps.GetThreadsAsync();

                case "thread_switch":
                    return await _debugOps.SwitchThreadAsync(
                        GetParam<int>(request, "threadId", required: true)
                    );

                case "thread_set_frozen":
                    return await _debugOps.SetThreadFrozenAsync(
                        GetParam<int>(request, "threadId", required: true),
                        GetParam<bool>(request, "frozen")
                    );

                case "thread_get_callstack":
                    return await _debugOps.GetThreadCallStackAsync(
                        GetParam<int>(request, "threadId", required: true)
                    );

                // === Watch ===
                case "watch_add":
                    return await _debugOps.WatchAddAsync(
                        GetParam<string>(request, "expression", required: true)
                    );

                case "watch_remove":
                    return await _debugOps.WatchRemoveAsync(
                        GetParam<string>(request, "expression"),
                        GetParam<int>(request, "index")
                    );

                case "watch_list":
                    return await _debugOps.WatchListAsync();

                // === 进程管理 ===
                case "process_list_debugged":
                    return await _debugOps.ListDebuggedProcessesAsync();

                case "process_list_local":
                    return await _debugOps.ListProcessesAsync(
                        GetParam<string>(request, "filter")
                    );

                case "process_detach":
                    return await _debugOps.DetachProcessAsync(
                        GetParam<int>(request, "processId")
                    );

                case "process_terminate":
                    return await _debugOps.TerminateProcessAsync(
                        GetParam<int>(request, "processId", required: true)
                    );

                // === 即时窗口/高级调试 ===
                case "immediate_execute":
                    return await _debugOps.ImmediateExecuteAsync(
                        GetParam<string>(request, "expression", required: true),
                        GetParam<int>(request, "timeout") > 0 ? GetParam<int>(request, "timeout") : 5000
                    );

                case "module_list":
                    return await _debugOps.ListModulesAsync();

                case "register_list":
                    return await _debugOps.ListRegistersAsync(
                        GetParam<string>(request, "architecture") ?? "x64"
                    );

                case "register_get":
                    return await _debugOps.GetRegisterAsync(
                        GetParam<string>(request, "name", required: true)
                    );

                case "memory_read":
                    return await _debugOps.ReadMemoryAsync(
                        GetParam<string>(request, "address"),
                        GetParam<string>(request, "variable"),
                        GetParam<int>(request, "count") > 0 ? GetParam<int>(request, "count") : 64
                    );

                // === 异常设置 ===
                case "exception_settings_get":
                    return await _debugOps.GetExceptionSettingsAsync(
                        GetParam<string>(request, "group")
                    );

                case "exception_settings_set":
                    return await _debugOps.SetExceptionSettingsAsync(
                        GetParam<string>(request, "exceptionName", required: true),
                        GetParam<bool>(request, "breakWhenThrown")
                    );

                // === 并行调试 ===
                case "parallel_stacks":
                    return await _debugOps.ParallelStacksAsync();

                case "parallel_watch":
                    return await _debugOps.ParallelWatchAsync(
                        GetParam<string>(request, "expression", required: true)
                    );

                // === Output 窗口 ===
                case "output_write":
                    return await _debugOps.OutputWriteAsync(
                        GetParam<string>(request, "text", required: true),
                        GetParam<string>(request, "pane") ?? "VSDebugRemote"
                    );

                case "output_read":
                    return await _debugOps.OutputReadAsync(
                        GetParam<string>(request, "pane"),
                        GetParam<int>(request, "tail") > 0 ? GetParam<int>(request, "tail") : 200,
                        GetParam<string>(request, "pattern")
                    );

                case "output_clear":
                    return await _debugOps.OutputClearAsync(
                        GetParam<string>(request, "pane", required: true)
                    );

                // === 代码导航 ===
                case "code_goto_definition":
                    return await _debugOps.GotoDefinitionAsync(
                        GetParam<string>(request, "path", required: true),
                        GetParam<int>(request, "line", required: true),
                        GetParam<int>(request, "column", required: true)
                    );

                case "code_find_references":
                    return await _debugOps.FindReferencesAsync(
                        GetParam<string>(request, "path", required: true),
                        GetParam<int>(request, "line", required: true),
                        GetParam<int>(request, "column", required: true)
                    );

                case "code_goto_implementation":
                    return await _debugOps.GotoImplementationAsync(
                        GetParam<string>(request, "path", required: true),
                        GetParam<int>(request, "line", required: true),
                        GetParam<int>(request, "column", required: true)
                    );

                // === 调试属性 ===
                case "get_debug_properties":
                    return await _debugOps.GetDebugPropertiesAsync(
                        GetParam<string>(request, "project")
                    );

                case "set_debug_property":
                    return await _debugOps.SetDebugPropertyAsync(
                        GetParam<string>(request, "property", required: true),
                        GetParam<string>(request, "value", required: true),
                        GetParam<string>(request, "project")
                    );

                case "set_debug_properties":
                    var propsJson = GetParam<string>(request, "properties", required: true);
                    var propsDict = JsonConvert.DeserializeObject<Dictionary<string, string>>(propsJson);
                    return await _debugOps.SetDebugPropertiesAsync(
                        propsDict,
                        GetParam<string>(request, "project")
                    );

                // === 断点增强 ===
                case "breakpoint_set":
                    return await _debugOps.SetBreakpointAsync(
                        GetParam<string>(request, "file"),
                        GetParam<int>(request, "line"),
                        GetParam<string>(request, "functionName"),
                        GetParam<string>(request, "condition"),
                        GetParam<int>(request, "hitCount"),
                        GetParam<string>(request, "hitCountType")
                    );

                case "breakpoint_remove":
                    return await _debugOps.RemoveBreakpointAsync(
                        GetParam<string>(request, "file", required: true),
                        GetParam<int>(request, "line", required: true)
                    );

                case "breakpoint_enable":
                    return await _debugOps.EnableBreakpointAsync(
                        GetParam<string>(request, "file", required: true),
                        GetParam<int>(request, "line", required: true),
                        GetParam<bool>(request, "enabled")
                    );

                case "breakpoint_list":
                    return await _debugOps.ListBreakpointsAsync();

                default:
                    throw new ArgumentException($"Unknown method: {request.Method}");
            }
        }

        private T GetParam<T>(DebugRequest request, string name, bool required = false)
        {
            if (request.Params == null || !request.Params.ContainsKey(name))
            {
                if (required)
                    throw new ArgumentException($"Missing required parameter: {name}");
                return default(T);
            }

            var value = request.Params[name];
            if (value == null)
            {
                if (required)
                    throw new ArgumentException($"Parameter '{name}' cannot be null.");
                return default(T);
            }

            try
            {
                // 处理类型转换
                if (typeof(T) == typeof(int))
                {
                    return (T)(object)Convert.ToInt32(value);
                }
                if (typeof(T) == typeof(string))
                {
                    return (T)(object)value.ToString();
                }
                if (typeof(T) == typeof(bool))
                {
                    return (T)(object)Convert.ToBoolean(value);
                }

                return JsonConvert.DeserializeObject<T>(value.ToString());
            }
            catch (Exception ex)
            {
                throw new ArgumentException($"Invalid value for parameter '{name}': {ex.Message}");
            }
        }

        private string SerializeResponse(string id, bool success, object result, string error)
        {
            var response = new DebugResponse
            {
                Id = id,
                Success = success,
                Result = result,
                Error = error
            };

            return JsonConvert.SerializeObject(response, Formatting.None,
                new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });
        }
    }
}
