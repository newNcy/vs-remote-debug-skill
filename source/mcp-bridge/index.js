import { Server } from "@modelcontextprotocol/sdk/server/index.js";
import { StdioServerTransport } from "@modelcontextprotocol/sdk/server/stdio.js";
import {
  CallToolRequestSchema,
  ListToolsRequestSchema,
} from "@modelcontextprotocol/sdk/types.js";
import WebSocket from "ws";
import dgram from "dgram";
import { exec } from "child_process";

// ============================================================
// VSDebugRemote MCP Bridge Server
// 将 VSDebugRemote 的 WebSocket API 封装为 MCP 工具
// ============================================================

const DEFAULT_WS_PORT = 9229;
const UDP_DISCOVERY_PORT = 19230;

let cachedWsUrl = null;
let requestId = 0;

// UDP 发现 VS 实例
async function discoverInstances(timeoutMs = 2000) {
  return new Promise((resolve) => {
    const client = dgram.createSocket("udp4");
    client.bind(0, () => {
      client.setBroadcast(true);
    });

    const instances = [];
    const msg = Buffer.from("VSDEBUG_DISCOVER");

    client.send(msg, 0, msg.length, UDP_DISCOVERY_PORT, "255.255.255.255", (err) => {
      if (err) {
        client.close();
        resolve(instances);
        return;
      }
    });

    client.on("message", (data) => {
      try {
        const instance = JSON.parse(data.toString());
        instances.push(instance);
      } catch { }
    });

    setTimeout(() => {
      client.close();
      resolve(instances);
    }, timeoutMs);
  });
}

// 通过 WebSocket 发送请求到 VSDebugRemote
async function sendRequest(method, params = {}, wsUrl = null) {
  const url = wsUrl || cachedWsUrl || `ws://localhost:${DEFAULT_WS_PORT}/`;

  return new Promise((resolve, reject) => {
    const ws = new WebSocket(url);
    const id = `mcp-${++requestId}`;
    let timeout;

    ws.on("open", () => {
      ws.send(JSON.stringify({ id, method, params }));
      timeout = setTimeout(() => {
        ws.close();
        reject(new Error(`Request timeout after 30s: ${method}`));
      }, 30000);
    });

    ws.on("message", (data) => {
      try {
        const msg = JSON.parse(data.toString());
        // 跳过事件推送，只处理响应
        if (msg.id === id) {
          clearTimeout(timeout);
          ws.close();
          resolve(msg);
        }
      } catch { }
    });

    ws.on("error", (err) => {
      clearTimeout(timeout);
      reject(new Error(`WebSocket error: ${err.message}. Is VSDebugRemote running in VS?`));
    });

    ws.on("close", () => {
      clearTimeout(timeout);
    });
  });
}

// 自动发现并连接第一个 VS 实例
async function autoConnect() {
  const instances = await discoverInstances(1500);
  if (instances.length > 0) {
    cachedWsUrl = instances[0].url || `ws://localhost:${instances[0].port}/`;
    return instances;
  }
  // 降级尝试默认端口
  cachedWsUrl = `ws://localhost:${DEFAULT_WS_PORT}/`;
  return [];
}

// ============================================================
// MCP 工具定义
// ============================================================

// 动态搜索 VS 安装路径（支持 2017/2019/2022/2025，各版本）
import fs from "fs";
import path from "path";

function findDevenv() {
  const baseDirs = [
    "C:\\Program Files\\Microsoft Visual Studio",
    "C:\\Program Files (x86)\\Microsoft Visual Studio",
  ];
  const versions = ["2025", "2022", "2019", "2017"];
  const editions = ["Enterprise", "Professional", "Community"];

  for (const base of baseDirs) {
    for (const ver of versions) {
      for (const ed of editions) {
        const p = path.join(base, ver, ed, "Common7", "IDE", "devenv.exe");
        if (fs.existsSync(p)) return p;
      }
    }
  }
  return null;
}

// 解决方案别名映射（可通过环境变量 VS_SOLUTION_ALIASES 注入，格式：alias1=path1;alias2=path2）
const SOLUTION_ALIASES = {};
if (process.env.VS_SOLUTION_ALIASES) {
  for (const entry of process.env.VS_SOLUTION_ALIASES.split(";")) {
    const [key, val] = entry.split("=", 2);
    if (key && val) SOLUTION_ALIASES[key.trim().toLowerCase()] = val.trim();
  }
}

// 用 VS 打开解决方案
function openSolution(slnPath) {
  return new Promise((resolve, reject) => {
    const devenv = findDevenv();
    if (!devenv) {
      reject(new Error("找不到 Visual Studio 安装路径。请确认已安装 VS 2019 或 VS 2022。"));
      return;
    }

    if (!fs.existsSync(slnPath)) {
      reject(new Error(`解决方案文件不存在: ${slnPath}`));
      return;
    }

    // 使用 start 命令异步启动，不阻塞
    const cmd = `start "" "${devenv}" "${slnPath}"`;
    exec(cmd, { shell: "cmd.exe" }, (error) => {
      if (error) {
        reject(new Error(`启动 VS 失败: ${error.message}`));
      } else {
        resolve({ devenv, slnPath });
      }
    });
  });
}

const TOOLS = [
  // === 打开项目 ===
  {
    name: "vs_open_solution",
    description: "用 Visual Studio 打开解决方案文件(.sln)。支持通过环境变量 VS_SOLUTION_ALIASES 配置别名。VS 启动后 VSDebugRemote 插件会自动加载。",
    inputSchema: {
      type: "object",
      properties: {
        solution: { type: "string", description: "解决方案(.sln)完整路径，或通过 VS_SOLUTION_ALIASES 环境变量配置的别名" }
      },
      required: ["solution"]
    }
  },

  // === 发现 ===
  {
    name: "vs_discover",
    description: "发现所有运行中的 Visual Studio 实例（通过 UDP 广播）。返回实例列表包含端口、PID、解决方案名等信息。",
    inputSchema: {
      type: "object",
      properties: {
        timeout: { type: "number", description: "发现超时时间(毫秒)，默认2000" }
      }
    }
  },
  {
    name: "vs_connect",
    description: "连接到指定的 VS 实例。如果不指定参数，会自动发现并连接第一个实例。",
    inputSchema: {
      type: "object",
      properties: {
        port: { type: "number", description: "WebSocket端口号（如9229）" },
        url: { type: "string", description: "完整的WebSocket URL（如ws://localhost:9229/）" }
      }
    }
  },

  // === 调试会话 ===
  {
    name: "vs_start_debugging",
    description: "启动调试会话。需要指定可执行文件路径和工作目录。",
    inputSchema: {
      type: "object",
      properties: {
        fileFullPath: { type: "string", description: "可执行文件完整路径" },
        workingDirectory: { type: "string", description: "工作目录" },
        testName: { type: "string", description: "可选：测试名称" },
        configurationName: { type: "string", description: "可选：配置名称" }
      },
      required: ["fileFullPath", "workingDirectory"]
    }
  },
  {
    name: "vs_stop_debugging",
    description: "停止当前调试会话",
    inputSchema: { type: "object", properties: {} }
  },
  {
    name: "vs_restart_debugging",
    description: "重启当前调试会话",
    inputSchema: { type: "object", properties: {} }
  },
  {
    name: "vs_get_session_info",
    description: "获取当前调试会话信息（状态、进程名等）",
    inputSchema: { type: "object", properties: {} }
  },

  // === 单步执行 ===
  {
    name: "vs_step_over",
    description: "单步执行（不进入函数）",
    inputSchema: { type: "object", properties: {} }
  },
  {
    name: "vs_step_into",
    description: "单步执行（进入函数）",
    inputSchema: { type: "object", properties: {} }
  },
  {
    name: "vs_step_out",
    description: "跳出当前函数",
    inputSchema: { type: "object", properties: {} }
  },
  {
    name: "vs_continue",
    description: "继续执行到下一个断点",
    inputSchema: { type: "object", properties: {} }
  },

  // === 文件操作 ===
  {
    name: "vs_open_file",
    description: "在 Visual Studio 中打开指定文件并跳转到指定行",
    inputSchema: {
      type: "object",
      properties: {
        fileFullPath: { type: "string", description: "文件完整路径" },
        line: { type: "number", description: "跳转到的行号（默认1）" }
      },
      required: ["fileFullPath"]
    }
  },

  // === 断点管理 ===
  {
    name: "vs_add_breakpoint",
    description: "在指定文件的指定行添加断点（通过行内容匹配，避免行号偏移问题）",
    inputSchema: {
      type: "object",
      properties: {
        fileFullPath: { type: "string", description: "文件完整路径" },
        lineContent: { type: "string", description: "目标行的代码内容（用于匹配）" }
      },
      required: ["fileFullPath", "lineContent"]
    }
  },
  {
    name: "vs_remove_breakpoint",
    description: "移除指定位置的断点",
    inputSchema: {
      type: "object",
      properties: {
        fileFullPath: { type: "string", description: "文件完整路径" },
        line: { type: "number", description: "行号" }
      },
      required: ["fileFullPath", "line"]
    }
  },
  {
    name: "vs_list_breakpoints",
    description: "列出所有活动断点",
    inputSchema: { type: "object", properties: {} }
  },
  {
    name: "vs_clear_all_breakpoints",
    description: "清除所有断点",
    inputSchema: { type: "object", properties: {} }
  },

  // === 变量和表达式 ===
  {
    name: "vs_get_variables",
    description: "获取当前断点处的变量值",
    inputSchema: {
      type: "object",
      properties: {
        scope: { type: "string", description: "作用域: local, global, all（默认local）", enum: ["local", "global", "all"] }
      }
    }
  },
  {
    name: "vs_evaluate",
    description: "在调试上下文中求值 C++ 表达式（如 this->m_id, pPlayer->GetLevel()）",
    inputSchema: {
      type: "object",
      properties: {
        expression: { type: "string", description: "要求值的C++表达式" }
      },
      required: ["expression"]
    }
  },
  {
    name: "vs_get_call_stack",
    description: "获取当前调用栈",
    inputSchema: { type: "object", properties: {} }
  },

  // === 进程附加 ===
  {
    name: "vs_attach_to_process",
    description: "附加调试器到指定进程（通过PID或进程名）",
    inputSchema: {
      type: "object",
      properties: {
        pid: { type: "number", description: "进程ID" },
        processName: { type: "string", description: "进程名（支持模糊匹配，不区分大小写）" }
      }
    }
  },
  {
    name: "vs_list_processes",
    description: "列出可附加的进程",
    inputSchema: {
      type: "object",
      properties: {
        filter: { type: "string", description: "按名称过滤" }
      }
    }
  },
  {
    name: "vs_detach_process",
    description: "分离已附加的进程（不终止进程）",
    inputSchema: {
      type: "object",
      properties: {
        pid: { type: "number", description: "要分离的进程ID（不填则分离所有）" }
      }
    }
  },

  // === 调试属性 ===
  {
    name: "vs_get_debug_properties",
    description: "获取项目的调试属性（命令、参数、工作目录、环境变量等）",
    inputSchema: {
      type: "object",
      properties: {
        project: { type: "string", description: "项目名（不填则使用启动项目）" }
      }
    }
  },
  {
    name: "vs_set_debug_property",
    description: "设置项目的单个调试属性（如 LocalDebuggerCommandArguments, LocalDebuggerWorkingDirectory 等）",
    inputSchema: {
      type: "object",
      properties: {
        property: { type: "string", description: "属性名" },
        value: { type: "string", description: "属性值" },
        project: { type: "string", description: "项目名（不填则使用启动项目）" }
      },
      required: ["property", "value"]
    }
  },
  {
    name: "vs_set_debug_properties",
    description: "批量设置项目的多个调试属性",
    inputSchema: {
      type: "object",
      properties: {
        properties: {
          type: "object",
          description: "属性键值对 {\"属性名\": \"属性值\", ...}",
          additionalProperties: { type: "string" }
        },
        project: { type: "string", description: "项目名（不填则使用启动项目）" }
      },
      required: ["properties"]
    }
  }
];

// ============================================================
// MCP 方法名 → VSDebugRemote 方法名映射
// ============================================================

const METHOD_MAP = {
  vs_open_file: "open_file",
  vs_start_debugging: "start_debugging",
  vs_stop_debugging: "stop_debugging",
  vs_restart_debugging: "restart_debugging",
  vs_get_session_info: "get_session_info",
  vs_step_over: "step_over",
  vs_step_into: "step_into",
  vs_step_out: "step_out",
  vs_continue: "continue_execution",
  vs_add_breakpoint: "add_breakpoint",
  vs_remove_breakpoint: "remove_breakpoint",
  vs_list_breakpoints: "list_breakpoints",
  vs_clear_all_breakpoints: "clear_all_breakpoints",
  vs_get_variables: "get_variables_values",
  vs_evaluate: "evaluate_expression",
  vs_get_call_stack: "get_call_stack",
  vs_attach_to_process: "attach_to_process",
  vs_list_processes: "list_processes",
  vs_detach_process: "detach_process",
  vs_get_debug_properties: "get_debug_properties",
  vs_set_debug_property: "set_debug_property",
  vs_set_debug_properties: "set_debug_properties",
};

// ============================================================
// MCP Server 初始化
// ============================================================

const server = new Server(
  {
    name: "vsdebug-remote",
    version: "1.0.0",
  },
  {
    capabilities: {
      tools: {},
    },
  }
);

// 注册工具列表
server.setRequestHandler(ListToolsRequestSchema, async () => {
  return { tools: TOOLS };
});

// 处理工具调用
server.setRequestHandler(CallToolRequestSchema, async (request) => {
  const { name, arguments: args } = request.params;

  try {
    // === 打开解决方案（本地执行，无需 WebSocket） ===
    if (name === "vs_open_solution") {
      const solution = args?.solution || "";
      // 解析别名
      const slnPath = SOLUTION_ALIASES[solution.toLowerCase()] || solution;

      try {
        const result = await openSolution(slnPath);
        return {
          content: [{
            type: "text",
            text: JSON.stringify({
              status: "launching",
              devenv: result.devenv,
              solution: result.slnPath,
              message: "Visual Studio 正在启动，请等待几秒后 VSDebugRemote 插件将自动加载。可使用 vs_discover 检查是否就绪。"
            }, null, 2)
          }]
        };
      } catch (err) {
        return {
          content: [{ type: "text", text: `Error: ${err.message}` }],
          isError: true
        };
      }
    }

    // === 特殊处理的本地方法 ===
    if (name === "vs_discover") {
      const timeout = args?.timeout || 2000;
      const instances = await discoverInstances(timeout);
      if (instances.length > 0) {
        cachedWsUrl = instances[0].url || `ws://localhost:${instances[0].port}/`;
      }
      return {
        content: [{
          type: "text",
          text: JSON.stringify({
            instances,
            count: instances.length,
            connected: cachedWsUrl
          }, null, 2)
        }]
      };
    }

    if (name === "vs_connect") {
      if (args?.url) {
        cachedWsUrl = args.url;
      } else if (args?.port) {
        cachedWsUrl = `ws://localhost:${args.port}/`;
      } else {
        await autoConnect();
      }
      return {
        content: [{
          type: "text",
          text: JSON.stringify({ connected: cachedWsUrl }, null, 2)
        }]
      };
    }

    // === WebSocket 转发方法 ===
    const wsMethod = METHOD_MAP[name];
    if (!wsMethod) {
      return {
        content: [{ type: "text", text: `Unknown tool: ${name}` }],
        isError: true
      };
    }

    // 确保已连接
    if (!cachedWsUrl) {
      await autoConnect();
    }

    // 构造参数（批量设置属性需要特殊处理）
    let params = args || {};
    if (name === "vs_set_debug_properties" && params.properties) {
      // MCP 传入的是对象，VSDebugRemote 期望 JSON 字符串
      params = {
        properties: JSON.stringify(params.properties),
        project: params.project
      };
    }

    const response = await sendRequest(wsMethod, params);

    if (response.success) {
      // 添加断点成功后，自动在 VS 中打开文件并跳转到断点行
      if (name === "vs_add_breakpoint" && response.result) {
        const filePath = args?.fileFullPath || response.result?.file;
        const line = response.result?.line || response.result?.lineNumber || 1;
        if (filePath) {
          try {
            await sendRequest("open_file", { fileFullPath: filePath, line });
          } catch (e) {
            // 打开文件失败不影响断点结果
          }
        }
      }

      return {
        content: [{
          type: "text",
          text: JSON.stringify(response.result, null, 2)
        }]
      };
    } else {
      return {
        content: [{
          type: "text",
          text: `Error: ${response.error || JSON.stringify(response)}`
        }],
        isError: true
      };
    }
  } catch (error) {
    return {
      content: [{
        type: "text",
        text: `Error: ${error.message}\n\nTip: 请确保 Visual Studio 已打开且 VSDebugRemote 插件已加载。`
      }],
      isError: true
    };
  }
});

// 启动 MCP Server
async function main() {
  // 尝试自动发现 VS 实例
  await autoConnect();

  const transport = new StdioServerTransport();
  await server.connect(transport);
}

main().catch((error) => {
  process.stderr.write(`MCP Server fatal error: ${error.message}\n`);
  process.exit(1);
});
