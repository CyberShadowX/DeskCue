using System.Text;

namespace DeskCue.Services;

/// <summary>The installed skill is a small entry point; the running server owns the current specification.</summary>
internal static class AgentSkillPackage
{
    internal static readonly UTF8Encoding Utf8NoBom = new(false, true);

    internal const string McpInstructions = "For DeskCue widget work, call deskcue_get_widget_spec first to read the current runtime contract, and call deskcue_get_studio_context when collaborating with an open Widget Workshop session. A local skill is optional. deskcue_upsert_widget stages by default and leaves the desktop unchanged. Commit only after user confirmation by calling deskcue_upsert_widget with { \"commit\": true, \"stageId\": \"<stageId>\" } (omit manifestJson on stageId-only commits).";
    internal const string Markdown = """
---
name: deskcue-widget
description: Create, edit, preview, and update native DeskCue desktop widgets through the DeskCue MCP tools. Use when the user asks to build or change a DeskCue widget or send widget telemetry.
---

# DeskCue widget workflow

1. Discover the `deskcue` MCP tools and call `deskcue_get_widget_spec` before designing or changing a widget. That tool returns the current runtime specification. Use `deskcue_get_capability_spec` for individual capabilities, and call `deskcue_get_studio_context` to inspect any open Widget Workshop draft or selected node. Do not use a cached manifest schema as the authority.
2. Read the existing widget before changing it. Validate the manifest with `deskcue_validate_manifest`.
3. `deskcue_upsert_widget` is STAGE-BY-DEFAULT. Without `commit`, it returns a `stageId` and does not change the desktop. Present the proposed result for review.
4. Only after the user confirms, call `deskcue_upsert_widget` with `{ "commit": true, "stageId": "<stageId>" }` (`manifestJson` omitted on `stageId`-only commits). Reusing a committed `stageId` is idempotent. A file save in a draft workspace updates the preview, not the desktop.
5. Use `deskcue_capture_widget_preview` to inspect a live widget when appropriate. `deskcue_push_widget_data` changes live widget state; use it only when the user asks for those updates.

If tools are missing, ask the user to configure DeskCue in their client and follow its refresh or trust instructions. Do not edit client trust stores, bypass approvals, or scan unrelated repositories. A missing skill does not prevent MCP use: the specification is also available directly from `deskcue_get_widget_spec`.
""";

    internal static bool HasValidFrontmatter(string content)
    {
        if (!content.StartsWith("---\n", StringComparison.Ordinal) && !content.StartsWith("---\r\n", StringComparison.Ordinal)) return false;
        string[] lines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        int end = Array.IndexOf(lines, "---", 1);
        if (end < 0) return false;
        return lines.Take(end).Contains("name: deskcue-widget", StringComparer.Ordinal) &&
            lines.Take(end).Any(line => line.StartsWith("description: ", StringComparison.Ordinal) && line.Length > 13);
    }
}
