'use strict';
/**
 * bridges.js — TaskbarPulse 通知桥统一看门狗（单 node 进程，无 cmd 包装）
 *
 * 以子进程方式运行 wb_bridge.js / gpt_bridge.js / doubao_bridge.js，
 * 任一退出后 5s 自动重启；本进程自身由「启动」文件夹的 VBS 开机拉起。
 */

const { spawn } = require('child_process');
const path = require('path');
const fs = require('fs');

const TP = process.env.LOCALAPPDATA ? path.join(process.env.LOCALAPPDATA, 'TaskbarPulse') : __dirname;
const BRIDGES = ['wb_bridge.js', 'gpt_bridge.js', 'doubao_bridge.js'];
const LOG_FILE = path.join(TP, 'logs', 'bridges-supervisor.log');
const RESTART_MS = 5000;

function log(msg) {
  const line = `${new Date().toISOString()} ${msg}\n`;
  try { fs.appendFileSync(LOG_FILE, line); } catch (_) { /* ignore */ }
}

for (const name of BRIDGES) {
  const script = path.join(TP, name);
  if (!fs.existsSync(script)) { log(`skip missing ${name}`); continue; }
  let restarting = false;
  const start = () => {
    const child = spawn(process.execPath, [script], { windowsHide: true, stdio: 'ignore' });
    log(`spawned ${name} pid=${child.pid}`);
    child.on('exit', (code, sig) => {
      log(`${name} exited code=${code} sig=${sig}; restart in ${RESTART_MS}ms`);
      if (!restarting) { restarting = true; setTimeout(() => { restarting = false; start(); }, RESTART_MS); }
    });
    child.on('error', (e) => log(`spawn error ${name}: ${e.message}`));
  };
  start();
}

process.on('SIGTERM', () => process.exit(0));
log('supervisor started');
