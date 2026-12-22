import { render } from "@opentui/solid";
import { LiuniumClient } from "@liunium/client";
import { LiuniumTuiApp } from "./app";
import { createAppStore } from "./context/store";

const gatewayUrl = process.env.LIUNIUM_GATEWAY_URL ?? "http://127.0.0.1:5000";
const gatewayToken = process.env.LIUNIUM_GATEWAY_TOKEN;
const workspace = process.env.LIUNIUM_WORKSPACE ?? process.cwd();
const mode = process.env.LIUNIUM_MODE ?? "experts-core";

const client = new LiuniumClient({
  baseUrl: gatewayUrl,
  hostControlToken: gatewayToken,
});

const controller = createAppStore(client, workspace, mode);

await render(() => <LiuniumTuiApp controller={controller} />, {
  exitOnCtrlC: false,
  targetFps: 30,
  useMouse: true,
});
