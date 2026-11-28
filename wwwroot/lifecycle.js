(() => {
  let socket;
  let reconnectTimer;
  let pageClosing = false;

  function emitServiceState(online) {
    window.dispatchEvent(new CustomEvent('dashboard-service-state', { detail: { online } }));
  }

  function reconnectSoon() {
    clearTimeout(reconnectTimer);
    if (!pageClosing) reconnectTimer = setTimeout(connect, 1000);
  }

  function connect() {
    if (pageClosing || socket?.readyState === WebSocket.OPEN || socket?.readyState === WebSocket.CONNECTING) return;
    clearTimeout(reconnectTimer);
    const protocol = location.protocol === 'https:' ? 'wss:' : 'ws:';
    socket = new WebSocket(`${protocol}//${location.host}/api/lifecycle`);
    socket.addEventListener('open', () => emitServiceState(true));
    socket.addEventListener('close', () => {
      emitServiceState(false);
      reconnectSoon();
    });
  }

  window.addEventListener('pagehide', () => {
    pageClosing = true;
    clearTimeout(reconnectTimer);
    if (socket?.readyState === WebSocket.OPEN) socket.close(1000, 'window closed');
  });
  window.addEventListener('pageshow', () => {
    pageClosing = false;
    connect();
  });
  document.addEventListener('visibilitychange', () => {
    if (document.visibilityState === 'visible') {
      pageClosing = false;
      connect();
    }
  });

  connect();
})();
