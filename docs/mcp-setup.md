# Use Benson from a coding agent on Mac

Benson runs as a local MCP server over standard input and output (stdio). The client starts the Benson executable on the Mac whose desktop you want to control. No HTTP URL or separate server is needed.

Install `Benson.app` in `/Applications`, open it once, and follow its setup. Allow Accessibility for desktop controls and Screen Recording if you intend to use screenshots. macOS may ask for these permissions for the app that starts Benson, such as T3 Code or your terminal, so allow them there too.

Password managers, apps you hide in Benson, and browsers on a bank, payment or password manager site are left out of what the client gets. Close anything else that you don't want it to see. See [how Benson handles privacy](how-it-works.md).

## T3 Code

1. Open **Settings → MCP** for the local Mac environment and choose **Add server** in the section for servers your agents use.
2. Add a local command with these values:

   | Field | Value |
   | --- | --- |
   | Name | `benson` |
   | Command | `/Applications/Benson.app/Contents/MacOS/Benson` |
   | Arguments | `--mcp` (one argument) |

   Leave environment variables empty. Keep the executable path and the argument in separate fields. If you installed Benson elsewhere, use the absolute path to that app bundle's `Contents/MacOS/Benson` executable.
3. Save the entry and start a new thread on that Mac. With a non-sensitive window in front, ask: “Use `benson_desktop_context` to report the name of the frontmost app. Don't click or type.”

This adds tools to the agent; it does not replace T3 Code's built-in computer-use tools. To make the preference explicit, add this to your agent instructions:

> For native macOS tasks, prefer the `benson_*` tools when available. Verify the result, and ask me if Benson refuses an action that requires confirmation.

## Other MCP clients

Use the same executable and argument in any local client that supports stdio MCP. For clients that accept an `mcpServers` JSON object, the entry looks like this:

```json
{
  "mcpServers": {
    "benson": {
      "command": "/Applications/Benson.app/Contents/MacOS/Benson",
      "args": ["--mcp"]
    }
  }
}
```

If the tools are missing, check that the client is running the server on the Mac, that the command points to the executable rather than the `.app` folder, and that `--mcp` is a separate argument. If tools are listed but desktop reads or screenshots fail, check the macOS permissions. Start with a check that only reads before you ask the agent to click or type.

## Whole tasks

Besides the single steps (`benson_click`, `benson_type` and so on), a client can hand over a whole task:

- **`benson_run`** does a task on the screen with the model you set up in Benson, and returns what it did. It is usually quicker than the client going click by click, because Benson looks, decides and acts without a round trip to the client. It uses your pointer, keyboard and front window. Nobody is asked anything meanwhile: a step that needs your yes is skipped and reported, so the client can ask you. The same from a terminal: `/Applications/Benson.app/Contents/MacOS/Benson --run "open Calendar"`.
- **`benson_background`** does a task on websites in a small browser of Benson's own, in the corner of the screen, while you go on working. `start` returns at once and `status` gives the result; up to three run at a time. This browser isn't signed in anywhere and keeps nothing when the client ends. Click its card to sign in by hand. Whatever sends, pays or posts waits for your yes on the card, and the client can't give it. It can't use your apps or upload files.

Both use the AI model set up in Benson, and count towards its daily limit.
