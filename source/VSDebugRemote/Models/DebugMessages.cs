using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using System.Collections.Generic;

namespace VSDebugRemote.Models
{
    /// <summary>
    /// WebSocket请求消息
    /// </summary>
    public class DebugRequest
    {
        [JsonProperty("id")]
        public string Id { get; set; }

        [JsonProperty("method")]
        public string Method { get; set; }

        [JsonProperty("params")]
        public Dictionary<string, object> Params { get; set; } = new Dictionary<string, object>();
    }

    /// <summary>
    /// WebSocket响应消息
    /// </summary>
    public class DebugResponse
    {
        [JsonProperty("id")]
        public string Id { get; set; }

        [JsonProperty("success")]
        public bool Success { get; set; }

        [JsonProperty("result")]
        public object Result { get; set; }

        [JsonProperty("error")]
        public string Error { get; set; }
    }

    /// <summary>
    /// 服务端主动推送事件
    /// </summary>
    public class DebugEvent
    {
        [JsonProperty("event")]
        public string Event { get; set; }

        [JsonProperty("data")]
        public object Data { get; set; }
    }

    /// <summary>
    /// 断点信息
    /// </summary>
    public class BreakpointInfo
    {
        [JsonProperty("file")]
        public string File { get; set; }

        [JsonProperty("line")]
        public int Line { get; set; }

        [JsonProperty("enabled")]
        public bool Enabled { get; set; }

        [JsonProperty("condition")]
        public string Condition { get; set; }

        [JsonProperty("hitCount")]
        public int HitCount { get; set; }

        [JsonProperty("functionName")]
        public string FunctionName { get; set; }
    }

    /// <summary>
    /// 变量信息
    /// </summary>
    public class VariableInfo
    {
        [JsonProperty("name")]
        public string Name { get; set; }

        [JsonProperty("value")]
        public string Value { get; set; }

        [JsonProperty("type")]
        public string Type { get; set; }

        [JsonProperty("hasChildren")]
        public bool HasChildren { get; set; }
    }

    /// <summary>
    /// 表达式求值结果
    /// </summary>
    public class EvaluationResult
    {
        [JsonProperty("expression")]
        public string Expression { get; set; }

        [JsonProperty("value")]
        public string Value { get; set; }

        [JsonProperty("type")]
        public string Type { get; set; }

        [JsonProperty("isValid")]
        public bool IsValid { get; set; }
    }

    /// <summary>
    /// 调试会话状态
    /// </summary>
    public class DebugSessionInfo
    {
        [JsonProperty("isActive")]
        public bool IsActive { get; set; }

        [JsonProperty("mode")]
        public string Mode { get; set; }

        [JsonProperty("processName")]
        public string ProcessName { get; set; }

        [JsonProperty("processId")]
        public int ProcessId { get; set; }

        [JsonProperty("currentFile")]
        public string CurrentFile { get; set; }

        [JsonProperty("currentLine")]
        public int CurrentLine { get; set; }

        [JsonProperty("currentFunction")]
        public string CurrentFunction { get; set; }
    }

    /// <summary>
    /// 调用栈帧
    /// </summary>
    public class StackFrameInfo
    {
        [JsonProperty("index")]
        public int Index { get; set; }

        [JsonProperty("functionName")]
        public string FunctionName { get; set; }

        [JsonProperty("file")]
        public string File { get; set; }

        [JsonProperty("line")]
        public int Line { get; set; }

        [JsonProperty("module")]
        public string Module { get; set; }
    }

    /// <summary>
    /// 线程信息
    /// </summary>
    public class ThreadInfo
    {
        [JsonProperty("id")]
        public int Id { get; set; }

        [JsonProperty("name")]
        public string Name { get; set; }

        [JsonProperty("isFrozen")]
        public bool IsFrozen { get; set; }

        [JsonProperty("isActive")]
        public bool IsActive { get; set; }

        [JsonProperty("location")]
        public string Location { get; set; }
    }

    /// <summary>
    /// Watch 表达式信息
    /// </summary>
    public class WatchInfo
    {
        [JsonProperty("index")]
        public int Index { get; set; }

        [JsonProperty("expression")]
        public string Expression { get; set; }

        [JsonProperty("value")]
        public string Value { get; set; }

        [JsonProperty("type")]
        public string Type { get; set; }
    }

    /// <summary>
    /// 模块信息
    /// </summary>
    public class ModuleInfo
    {
        [JsonProperty("name")]
        public string Name { get; set; }

        [JsonProperty("path")]
        public string Path { get; set; }
    }

    /// <summary>
    /// 进程信息（已调试的进程）
    /// </summary>
    public class DebuggedProcessInfo
    {
        [JsonProperty("processId")]
        public int ProcessId { get; set; }

        [JsonProperty("name")]
        public string Name { get; set; }
    }

    /// <summary>
    /// 解决方案信息
    /// </summary>
    public class SolutionInfo
    {
        [JsonProperty("fullName")]
        public string FullName { get; set; }

        [JsonProperty("fileName")]
        public string FileName { get; set; }

        [JsonProperty("isOpen")]
        public bool IsOpen { get; set; }

        [JsonProperty("projectCount")]
        public int ProjectCount { get; set; }

        [JsonProperty("projects")]
        public List<ProjectBasicInfo> Projects { get; set; } = new List<ProjectBasicInfo>();
    }

    /// <summary>
    /// 项目基本信息
    /// </summary>
    public class ProjectBasicInfo
    {
        [JsonProperty("name")]
        public string Name { get; set; }

        [JsonProperty("fullName")]
        public string FullName { get; set; }

        [JsonProperty("kind")]
        public string Kind { get; set; }
    }

    /// <summary>
    /// 构建错误
    /// </summary>
    public class BuildErrorInfo
    {
        [JsonProperty("severity")]
        public string Severity { get; set; }

        [JsonProperty("description")]
        public string Description { get; set; }

        [JsonProperty("file")]
        public string File { get; set; }

        [JsonProperty("line")]
        public int Line { get; set; }

        [JsonProperty("column")]
        public int Column { get; set; }

        [JsonProperty("project")]
        public string Project { get; set; }
    }

    /// <summary>
    /// 搜索结果
    /// </summary>
    public class FindResultInfo
    {
        [JsonProperty("file")]
        public string File { get; set; }

        [JsonProperty("line")]
        public int Line { get; set; }

        [JsonProperty("text")]
        public string Text { get; set; }
    }

    /// <summary>
    /// 内存信息
    /// </summary>
    public class MemoryReadResult
    {
        [JsonProperty("address")]
        public string Address { get; set; }

        [JsonProperty("bytes")]
        public string Bytes { get; set; }

        [JsonProperty("ascii")]
        public string Ascii { get; set; }

        [JsonProperty("count")]
        public int Count { get; set; }
    }

    /// <summary>
    /// VS 状态信息
    /// </summary>
    public class VsStatusInfo
    {
        [JsonProperty("solution")]
        public SolutionInfo Solution { get; set; }

        [JsonProperty("activeDocument")]
        public ActiveDocumentInfo ActiveDocument { get; set; }

        [JsonProperty("debugMode")]
        public string DebugMode { get; set; }
    }

    /// <summary>
    /// 活动文档信息
    /// </summary>
    public class ActiveDocumentInfo
    {
        [JsonProperty("path")]
        public string Path { get; set; }

        [JsonProperty("language")]
        public string Language { get; set; }

        [JsonProperty("line")]
        public int Line { get; set; }

        [JsonProperty("column")]
        public int Column { get; set; }

        [JsonProperty("isDirty")]
        public bool IsDirty { get; set; }
    }

    /// <summary>
    /// 构建配置信息
    /// </summary>
    public class BuildConfigInfo
    {
        [JsonProperty("configuration")]
        public string Configuration { get; set; }

        [JsonProperty("platform")]
        public string Platform { get; set; }

        [JsonProperty("availableConfigurations")]
        public List<string> AvailableConfigurations { get; set; } = new List<string>();

        [JsonProperty("availablePlatforms")]
        public List<string> AvailablePlatforms { get; set; } = new List<string>();
    }

    /// <summary>
    /// Output窗口信息
    /// </summary>
    public class OutputPaneInfo
    {
        [JsonProperty("name")]
        public string Name { get; set; }

        [JsonProperty("content")]
        public string Content { get; set; }
    }
}
