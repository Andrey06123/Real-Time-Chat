// SignalR connection wrapper (uses the @microsoft/signalr browser bundle loaded as window.signalR).

const { signalR } = window;

/**
 * @param {() => string} getToken
 * @param {Record<string, Function>} handlers server event name -> handler
 * @param {(state: "connecting"|"connected"|"reconnecting"|"disconnected", resumed?: boolean) => void} onState
 */
export function createHub(getToken, handlers, onState) {
  const connection = new signalR.HubConnectionBuilder()
    .withUrl("/hubs/chat", { accessTokenFactory: getToken })
    .withAutomaticReconnect([0, 2000, 5000, 10000, 20000, 30000])
    .configureLogging(signalR.LogLevel.Warning)
    .build();

  for (const [event, handler] of Object.entries(handlers)) connection.on(event, handler);

  connection.onreconnecting(() => onState("reconnecting"));
  connection.onreconnected(() => onState("connected", true));
  connection.onclose(() => {
    onState("disconnected");
    scheduleRestart();
  });

  let stopped = false;
  let restartTimer = null;

  async function start(resumed = false) {
    onState("connecting");
    try {
      await connection.start();
      onState("connected", resumed);
    } catch {
      onState("disconnected");
      scheduleRestart();
    }
  }

  function scheduleRestart() {
    if (stopped || restartTimer) return;
    restartTimer = setTimeout(() => {
      restartTimer = null;
      start(true);
    }, 5000);
  }

  return {
    start: () => start(false),
    stop: async () => {
      stopped = true;
      clearTimeout(restartTimer);
      await connection.stop();
    },
    get connected() {
      return connection.state === signalR.HubConnectionState.Connected;
    },
    /** Invokes a hub method; HubException messages surface as Error.message (without the SignalR prefix). */
    invoke: async (method, ...args) => {
      try {
        return await connection.invoke(method, ...args);
      } catch (err) {
        const msg = String(err?.message ?? err).replace(/^.*HubException:\s*/, "");
        throw new Error(msg);
      }
    },
    /** Fire-and-forget for best-effort signals like typing indicators. */
    send: (method, ...args) => {
      if (connection.state === signalR.HubConnectionState.Connected) connection.send(method, ...args).catch(() => {});
    },
  };
}
