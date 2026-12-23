# CodexLink 4.1 · ChatGPT / Codex 五次重连修复

代理能上网，但发送消息反复出现 Reconnecting 1/5 到 5/5 时，请保持代理运行，退出旧版助手，打开 CodexLink.exe，点击「检测并修复重连」。

1. 助手并行比较当前 Codex CLI 配置与指定本机代理，分别检测三轮 HTTP 和 WebSocket 握手。当前全部通过时不修改设置。
2. 当前至少一轮未通过且本机代理三轮全通过时，确认地址可信后允许修复。助手保存恢复记录，开启 Windows 系统代理并设置 respect_system_proxy = true。已有恢复记录时不会覆盖。
3. 助手自动复测。当前连接三轮全通过且代理地址与开关符合预期时保留设置，否则尝试自动回退。若回退出错，请查看提示并使用「恢复原状」。
4. 成功后从托盘完全退出 ChatGPT / Codex，重开并重试原任务。可随时使用「仅检测」进行只读检查。

仅支持 Windows 已保存的 127.0.0.1:端口 HTTP 或混合代理。两组测试可能经过同一节点。若两组都失败，核对端口、节点及分流。若均通过仍断线，请在故障发生时重测并核对代理日志。握手无法保证长连接，也无法覆盖桌面应用的全部请求。1.1.1.1 的选路仅供参考，无需预先切换 TUN，全信任桌面版通常无需 UWP 回环豁免。

## 对其他软件的影响

浏览器等跟随 Windows 系统代理的软件也会把请求交给本机代理。是否走远程节点由代理规则决定。代理停止但系统代理仍开启时，部分软件可能无法联网。退出助手或删除 EXE 不会撤销设置，建议先恢复再删除。

配置和恢复记录分别为 CODEX_HOME 目录下的 config.toml 和 codexlink-v3.undo，默认目录为 %USERPROFILE%\.codex。恢复记录只保存原开关、修改类型和本机代理地址。请勿上传个人配置、凭据或恢复记录。助手不修改 hosts、TUN 或 UWP 豁免，不安装服务。

## 后续开发

当前版本为 4.1，文件夹名称中的 3.3 是历史版本号。入口和修复逻辑均在 src/CodexLink.cs。Diagnose 负责检测，Result.eligible 判断能否修复，Repair 负责应用、复测和失败回退。修改前请保留对 codexlink-v3.undo 的兼容性。

原仓库为 [SemperCrescit/codex-link-windows](https://github.com/SemperCrescit/codex-link-windows)。本目录没有 Git 历史，发布前请先核对远端版本。构建前关闭助手，输出统一使用 CodexLink.exe，避免保留多份程序。

## 构建与测试

需要 Windows x64、.NET Framework 4.8、安装在当前用户 LocalAppData 下的 OpenAI/Codex/bin 目录中的 Codex CLI，以及已存在的 config.toml。CLI 需支持 doctor --network-only --json 和 respect_system_proxy。复杂 TOML 写法、PAC 和多代理配置暂不支持。

在源码根目录运行 build.cmd 生成未签名的 CodexLink.exe。在 PowerShell 中执行以下命令。

```powershell
.\CodexLink.exe --selftest | Out-String
.\CodexLink.exe --canceltest | Out-String
.\CodexLink.exe --check | Out-String
```

第一项使用临时配置和模拟的系统开关，后两项会访问网络。无需管理员权限。

## 致谢与许可

参考 [codex-connect-fix](https://github.com/xw1225/codex-connect-fix) 的代理排查思路。独立社区工具，与 OpenAI 无隶属关系。采用 MIT 许可证。
