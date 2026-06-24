# VSDebugRemote API 参考

## 概述

VSDebugRemote 是一个 Visual Studio 扩展插件，通过 WebSocket 暴露调试器接口，允许远程（如 AI 代理）控制 VS 的调试功能。

## 连接

- **WebSocket 端口**：从 9229 开始，多实例自动递增
- **UDP 发现端口**：19230（固定，所有实例共用）

发送 UDP 广播 `VSDEBUG_DISCOVER` 到端口 19230 即可发现所有运行中的 VS 实例。

## API 方法

### 调试会话控制

| 方法 | 参数 | 说明 |
|------|------|------|
| `start_debugging` | `fileFullPath`（必需）, `workingDirectory`（必需）, `testName`, `configurationName` | 启动调试会话 |
| `stop_debugging` | 无 | 停止当前调试会话 |
| `restart_debugging` | 无 | 重启当前调试会话 |
| `get_session_info` | 无 | 获取当前调试会话信息 |

### 单步执行

| 方法 | 参数 | 说明 |
|------|------|------|
| `step_over` | 无 | 执行下一行（不进入函数） |
| `step_into` | 无 | 进入函数调用 |
| `step_out` | 无 | 跳出当前函数 |
| `continue_execution` | 无 | 继续执行到下一个断点 |

### 断点管理

| 方法 | 参数 | 说明 |
|------|------|------|
| `add_breakpoint` | `fileFullPath`（必需）, `lineContent`（必需） | 通过行内容匹配添加断点 |
| `remove_breakpoint` | `fileFullPath`（必需）, `line`（必需） | 移除指定行的断点 |
| `clear_all_breakpoints` | 无 | 清除所有断点 |
| `list_breakpoints` | 无 | 列出所有活动断点 |

### 变量和表达式

| 方法 | 参数 | 说明 |
|------|------|------|
| `get_variables_values` | `scope`（可选: 'local', 'global', 'all'） | 获取当前执行点的变量值 |
| `evaluate_expression` | `expression`（必需） | 在调试上下文中求值表达式 |
| `get_call_stack` | 无 | 获取当前调用栈 |

### 进程附加

| 方法 | 参数 | 说明 |
|------|------|------|
| `attach_to_process` | `pid`（可选）, `processName`（可选，模糊匹配） | 附加到指定进程调试 |
| `list_processes` | `filter`（可选） | 列出可附加的进程 |
| `detach_process` | `pid`（可选） | 分离已附加的进程（不终止） |

### 调试属性

| 方法 | 参数 | 说明 |
|------|------|------|
| `get_debug_properties` | `project`（可选） | 获取项目调试属性 |
| `set_debug_property` | `property`（必需）, `value`（必需）, `project`（可选） | 设置单个调试属性 |
| `set_debug_properties` | `properties`（必需，JSON 对象）, `project`（可选） | 批量设置调试属性 |

## 推送事件

| 事件名 | 触发时机 | 数据 |
|--------|----------|------|
| `breakpoint_hit` | 命中断点进入中断模式 | file, line, function, reason |
| `running` | 从中断恢复执行 | reason |
| `session_ended` | 调试会话结束 | reason |
| `exception` | 未处理异常 | type, name, code, description |

## 消息格式

**请求：**
```json
{
    "id": "req-001",
    "method": "add_breakpoint",
    "params": {
        "fileFullPath": "C:\\Project\\main.cpp",
        "lineContent": "int result = Calculate()"
    }
}
```

**响应：**
```json
{
    "id": "req-001",
    "success": true,
    "result": {
        "file": "C:\\Project\\main.cpp",
        "line": 42,
        "enabled": true
    }
}
```

## 注意事项

1. 所有 DTE 操作在 UI 线程执行（通过 `JoinableTaskFactory`）
2. 大部分操作要求调试器处于特定状态（中断模式 / 设计模式）
3. `evaluate_expression` 支持 C++ 原生表达式语法（如 `this->m_id`）
4. `add_breakpoint` 通过行内容匹配而非行号，避免代码修改后行号偏移
5. `attach_to_process` 支持模糊匹配进程名（不区分大小写，可不带 .exe 后缀）
