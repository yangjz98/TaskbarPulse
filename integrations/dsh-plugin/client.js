/**
 * TaskbarPulse ← DSH 助手完成通知（Client 半）。
 *
 * 存在的理由只有一个：**跳会话只有渲染层做得到**。
 * Host 半负责「这一轮结束了」的通知，但要把用户带到「那条具体对话」，
 * 必须调用 `uiWorkspace.openSession(id)` —— 这是浏览器侧的服务。
 *
 * 深链接 `dsh://session/<id>` 实测无效（协议注册了，桌面端不激活也不路由），
 * 所以改成本机 HTTP 接力：TaskbarPulse 在 127.0.0.1:17891 上排队待跳转的会话，
 * 这里定时取走并调用 openSession。TaskbarPulse 没开时请求会失败，静默忽略即可。
 */
window.__ModuleLoader__.load({
  id: '@local/taskbarpulse-notify',
  factory(require) {
    // TaskbarPulse 的导航端点。必须是 127.0.0.1 且端口与 NavigateBridge 一致。
    const ENDPOINT = 'http://127.0.0.1:17891/navigate/pending';
    const HELLO_ENDPOINT = 'http://127.0.0.1:17891/navigate/hello';
    const POLL_MS = 700;

    // 两级心跳，用来分诊「没反应」到底卡在哪一层：
    //   stage=module  模块被求值了 —— 说明 client bundle 已经被页面加载
    //   stage=apply   apply 被调用了 —— 说明注入的 uiWorkspace 已经就绪
    // 只有 module 没有 apply，就是服务没等到；两个都没有，就是 bundle 根本没加载。
    const hello = (stage) =>
      fetch(`${HELLO_ENDPOINT}?stage=${stage}`, { cache: 'no-store' }).catch(() => {});

    hello('module');

    return {
      // 需要 uiWorkspace 服务（openSession）才能跳转。
      inject: ['uiWorkspace'],

      apply(ctx) {
        let stopped = false;

        hello('apply');

        const poll = async () => {
          if (stopped) return;
          try {
            const response = await fetch(ENDPOINT, { cache: 'no-store' });
            if (!response.ok) return;

            const payload = await response.json();
            const sessionId = payload && payload.sessionId;
            if (!sessionId || typeof sessionId !== 'string') return;

            // 走 DSH 自己的工作区导航：和用户在侧栏点开一条对话是同一条路径，
            // 因此不会绕过任何状态同步（草稿、滚动位置、视图选择）。
            ctx.uiWorkspace.openSession(sessionId);
          } catch {
            // TaskbarPulse 没在跑、端口被占、或页面刚启动还没连上，都当没事发生。
          }
        };

        const timer = setInterval(poll, POLL_MS);

        // 与 decoration 模板一致：清理函数交给 ctx.effect 管，卸载时自动撤掉定时器。
        ctx.effect(() => {
          return () => {
            stopped = true;
            clearInterval(timer);
          };
        }, 'taskbarpulse-notify: navigate poller');
      },
    };
  },
});
