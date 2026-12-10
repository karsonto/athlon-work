# ConPTY + xterm 手工验收清单

替换 EasyWindowsTerminalControl 后，合并前至少跑一遍：

## 工具接线（页面可不在前台）

- [ ] `terminal_open` 无 Terminal 页时会建 tab；`HasOpenTerminalTab == true`
- [ ] Ask 模式仍屏蔽 terminal_* 工具
- [ ] `terminal_send_input` → `terminal_read`（action=output / info）：切到 Files/Browser 后仍成功
- [ ] 切聊天会话后，agent 仍按 run `SessionId` 打到对应 bag 的 Terminal
- [ ] 重启按钮后旧 Session 已 Unregister，工具指向新 Session

## UI / 离屏不丢屏

- [ ] 开多个 Terminal 页，切工作区标签：屏幕内容与 cwd 保持
- [ ] 切聊天会话再切回：xterm scrollback 仍在
- [ ] Ctrl+= / Ctrl+- / 滚轮缩放改字号
- [ ] Ctrl+F 搜索命中缓冲
- [ ] 选区复制正常

## 本地与远程

- [ ] 本地 cmd / pwsh 各一轮交互
- [ ] SSH 远程：handshake 在 PTY Start 后计时（冷启动 WebView 不导致 5s 超时）
- [ ] 远程重启后工具仍可用

## 生命周期（防卡死）

- [ ] 关 Terminal 标签后 UI 仍可操作（不冻住）
- [ ] 有打开 Terminal 时退出 Athlon：进程正常退出，无长时间无响应
- [ ] 输出较多时关标签/退应用仍能退出（ClosePseudoConsole 须排空输出管道）
