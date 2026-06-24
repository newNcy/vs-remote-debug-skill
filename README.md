# VS Remote Debug — CodeBuddy Skill

一个 CodeBuddy Skill，让 AI 通过 MCP 协议远程控制 Visual Studio 2019 调试器。

安装此 Skill 后，你可以用自然语言让 CodeBuddy 帮你：设置断点、附加进程、单步调试、查看变量、表达式求值等，无需手动操作 VS。

## 功能

- 🔴 **断点管理** — 通过代码内容匹配设置断点，避免行号偏移问题
- 🔗 **附加进程** — 按名称模糊匹配，一句话附加目标进程
- 🔄 **单步执行** — Step Over / Step Into / Step Out / Continue
- 📊 **变量检查** — 查看当前作用域局部/全局变量
- 🧮 **表达式求值** — 在调试上下文中执行 C++ 原生表达式
- 📂 **打开文件** — 在 VS 中跳转到指定文件和行号
- 🚀 **启动/停止调试** — 远程启动、停止、重启调试会话
- 📡 **多实例发现** — UDP 广播自动探测所有运行中的 VS 实例

## 快速安装

将 skill 目录复制到 CodeBuddy skills 位置即可：

```powershell
Copy-Item -Recurse ".\skill\vs-remote-debug" "$env:USERPROFILE\.codebuddy\skills\vs-remote-debug"
```

**复制完成。** 首次使用时，在 CodeBuddy 对话中输入 **"初始化远程调试"**，AI 会通过对话逐步完成：

1. 检测 VS2019 是否安装了 VSDebugRemote 插件，未安装则自动安装
2. 部署 MCP Bridge 到用户主目录
3. 自动配置用户级 MCP 设置（全局生效，所有项目可用）
4. 验证与 VS 实例的连接

卸载时输入 **"卸载远程调试"**，AI 会逐步卸载 VS 插件、删除 MCP Bridge 并移除用户级 MCP 配置（Node.js 是否卸载会先征求确认）。

> 所有安装/卸载操作通过对话交互完成，无需手动运行脚本。

## 使用方式

安装后，在 CodeBuddy 中用自然语言即可触发此 Skill：

```
"在 main.cpp 的 HandleRequest 函数处设置断点"
"附加到 GameServer 进程"
"单步执行，然后看一下 m_player_id 的值"
"在 VS 中打开 config.h 第 100 行"
```

### 触发关键词

> 调试、断点、附加进程、在VS中打开文件、单步执行、变量、表达式求值、调用栈、VS调试器、debug、breakpoint、attach process、step over/into/out

## 工作原理

```
CodeBuddy (AI Agent)
    │
    │ MCP 协议
    ▼
MCP Bridge (Node.js)
    │
    │ WebSocket
    ▼
VSDebugRemote 扩展 (VS2019 内)
    │
    │ DTE2 自动化接口
    ▼
Visual Studio Debugger
```

1. **VSDebugRemote 扩展**：安装在 VS2019 中，通过 WebSocket 暴露调试器操作接口
2. **MCP Bridge**：将 WebSocket 接口封装为 MCP 工具，供 CodeBuddy 调用
3. **Skill**：告诉 CodeBuddy 何时使用这些工具，以及使用的最佳实践

## MCP 工具列表

| 工具 | 说明 | 关键参数 |
|------|------|----------|
| `vs_discover` | 发现运行中的 VS 实例 | `timeout`（可选） |
| `vs_connect` | 连接 VS 实例 | `port` 或 `url`（可选） |
| `vs_open_file` | 在 VS 中打开文件并跳转 | `fileFullPath`, `line` |
| `vs_add_breakpoint` | 添加断点（代码内容匹配） | `fileFullPath`, `lineContent` |
| `vs_remove_breakpoint` | 移除断点 | `fileFullPath`, `line` |
| `vs_list_breakpoints` | 列出所有断点 | — |
| `vs_clear_all_breakpoints` | 清除所有断点 | — |
| `vs_attach_to_process` | 附加到进程 | `pid` 或 `processName` |
| `vs_detach_process` | 分离进程 | `pid`（可选） |
| `vs_step_over` | 单步跳过 | — |
| `vs_step_into` | 单步进入 | — |
| `vs_step_out` | 单步跳出 | — |
| `vs_continue` | 继续执行 | — |
| `vs_get_variables` | 查看变量 | `scope`（local/global/all） |
| `vs_evaluate` | 表达式求值 | `expression` |
| `vs_get_call_stack` | 查看调用栈 | — |
| `vs_start_debugging` | 启动调试 | `fileFullPath`, `workingDirectory` |
| `vs_stop_debugging` | 停止调试 | — |

## 项目结构

```
VSDebugRemote/
├── README.md
├── skill/                              # 提供给用户的 CodeBuddy Skill
│   └── vs-remote-debug/
│       ├── SKILL.md                    # Skill 定义（触发条件、安装/卸载指令、使用规则）
│       ├── assets/
│       │   ├── mcp-bridge/             # MCP Bridge 服务（打包产物）
│       │   └── vsix/
│       │       └── VSDebugRemote.vsix  # VS 扩展安装包
│       └── references/
│           └── api-reference.md        # API 参考文档
└── source/                             # 项目源码（开发用）
    ├── VSDebugRemote.sln
    ├── VSDebugRemote/                  # VS 扩展源码（C#）
    └── mcp-bridge/                     # MCP Bridge 源码（Node.js/TypeScript）
```

## 环境要求

- **Visual Studio 2019**（含 C++ 工作负载）
- **Node.js** 16+（用于运行 MCP Bridge）
- **Windows**（VS 扩展仅支持 Windows）

## 从源码构建

### VS 扩展

1. 安装 **Visual Studio 2019** + **Visual Studio extension development** 工作负载
2. 打开 `source/VSDebugRemote.sln`
3. 编译生成 `VSDebugRemote.vsix`
4. 将 VSIX 复制到 `skill/vs-remote-debug/assets/vsix/`

### MCP Bridge

```powershell
cd source/mcp-bridge
npm install
npm run build
```

构建产物复制到 `skill/vs-remote-debug/assets/mcp-bridge/`。

## 故障排查

| 问题 | 解决方案 |
|------|----------|
| MCP 工具不可用 | 提示 CodeBuddy 重新加载 MCP 配置 |
| 无法发现 VS 实例 | 确认 VS2019 已打开且 VSDebugRemote 扩展已加载 |
| 表达式求值失败 | 确认调试器处于中断模式（暂停在断点处） |
| 断点未命中 | 确认进程已附加，且代码路径会被执行 |
| 扩展未加载 | 输入"初始化远程调试"重新安装 |

## License

MIT
