namespace Netor.Saynextor.Tools.Mcp;

internal static class McpHelp
{
    public const string Text =
        """
        mcp.tools - MCP 工具插件与配置管理

        用法:
          mcp.tools                                    以 RPC worker 模式运行（由宿主启动，不要手动运行）
          mcp.tools list                               列出配置: <id>\t<displayName>\t<enabled>；坏文件输出 diagnostic\t<errorCode>
          mcp.tools show <id>                          输出一个配置的完整 JSON
          mcp.tools add <jsonFile|->                   校验并写入一个配置（同 id 覆盖）；"-" 表示从标准输入读取 JSON
          mcp.tools remove <id> [<id>...]              删除一个或多个配置
          mcp.tools test <jsonFile|-> [--timeout <秒>]  试连一个配置但不保存：启动 server、initialize、tools/list
                                                       stdout 输出 {"ok":true,"tools":N} 或 {"ok":false,"code":"..."}
                                                       默认超时 20 秒，范围 1-120
          mcp.tools reload                             请求运行中的 worker 立即重载（经本机 Named Pipe）
          mcp.tools help | --help | -h                 显示本帮助

        退出码:
          0 成功 / 2 参数或配置无效（invalid_config、invalid_json、invalid_timeout）/ 1 失败（not_found、io_error 等）/ 3 reload 不可用（provider_not_running）

        配置字段（JSON，key 区分大小写，不接受未知字段）:
          Version            必须为 1
          Id                 ^[a-z][a-z0-9-]*$；文件名必须是 <Id>.json
          DisplayName        非空，仅用于展示
          Enabled            布尔；false 的 server 不启动（test 忽略该字段）
          Transport          "stdio" 或 "http"
          Command            stdio 必填：可执行名或路径
          Arguments          字符串数组，可省略
          WorkingDirectory   工作目录，可省略
          Environment        环境变量对象，可省略
          Url                http 必填：绝对 http/https 地址
          Authorization      http 可选：Bearer token

        配置位置:
          宿主传入 SAYNEXTOR_DATA_ROOT 时: <SAYNEXTOR_DATA_ROOT>/data/mcp/<id>.json
          未传入时: <mcp.tools 所在目录>/data/mcp/<id>.json

        热重载:
          worker 监听 data/mcp/*.json（约 300ms 防抖），add/remove 后自动生效，无需调用 reload。
          旧版本写在插件目录 data/mcp/ 下的配置会在首次启动时自动迁移，不覆盖已有目标文件。
        """;
}
