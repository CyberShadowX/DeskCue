# DeskCue 本地 MCP 接入

1. 在 DeskCue 的格子工坊里打开外部 AI 客户端接入，复制当前安装位置对应的命令。请使用自己安装的 DeskCue 程序。
2. 在客户端添加本地 stdio 服务，名称为 `deskcue`。命令填写 `DeskCue.exe` 的完整路径，参数单独填写 `--mcp`。保留已有配置，在客户端内确认信任。
3. 刷新客户端，先调用只读工具 `deskcue_get_widget_spec`，可传入 `{"detail":"compact"}`。如果工具没有出现，检查程序路径和接入诊断结果。
4. 如需开发说明，使用 DeskCue 在格子工作区生成的 `SKILL.md`、`API_REFERENCE.md` 和 `manifest.schema.json`。只测试接入时无需创建、修改或提交格子。

## Local MCP setup

1. Copy the command for your current installation from the external AI client setup in the DeskCue widget workshop.
2. Add a local stdio server named `deskcue`. Use the absolute path to your installed `DeskCue.exe` as the command and `--mcp` as its argument. Preserve existing settings and confirm trust in the client.
3. Reload the client, then check the read-only `deskcue_get_widget_spec` tool with `{"detail":"compact"}`. Check the executable path and connection diagnostics if the tool is missing.
4. The widget workspace includes a generated `SKILL.md`, `API_REFERENCE.md` and `manifest.schema.json`. A connection check requires no changes to widgets.
