# Codex 连接助手 · CodexLink 3.3

Windows 中文小工具，用于排查 Codex 发消息时反复重连的问题。它可以让 Codex 跟随 Windows 系统代理。网络检测通过只表示握手成功，无法保证长连接稳定。

## 使用

**本机只需设置一次，无需每次重复设置。设置完成后即可关闭助手。**

1. 保持 Clash 等本机代理运行。Windows 应已保存形如 `127.0.0.1:7897` 的 HTTP 或混合代理地址。仅支持 IPv4 本机地址。请确认代理来源可信。
2. 双击 `CodexLink.exe`，可直接点「一键设置」，保存后会自动检测。也可以单独点击「检测连接」。助手用 Codex CLI 对当前配置和显式指定代理各做三轮 HTTP 与 WebSocket 检测，可随时停止。两条路径可能相同。检测不会改动代理配置。
3. 点击「一键设置」后，助手检测代理并写入 `[features]` 下的 `respect_system_proxy = true`。系统代理原本关闭时也会打开。如有未通过的项目，请检查代理软件和节点后重测。全部通过后，请从托盘完全退出 ChatGPT / Codex，再从原图标打开。
4. 点「恢复原状」撤销助手对 Codex 开关的修改，然后重启应用。系统代理原先开启时保持现状。原先关闭且地址未变时，助手会将其关闭。其他软件随后更改同一开关时，请先核对当前状态。

## 对其他软件的影响

浏览器等跟随 Windows 系统代理的软件也会把请求交给本机代理。是否走远程节点由代理规则决定。代理停止但系统代理仍开启时，部分软件可能无法联网。退出助手或删除 EXE 不会撤销设置，建议先恢复再删除。

配置和恢复记录分别为 CODEX_HOME 目录下的 config.toml 和 codexlink-v3.undo，默认目录为 %USERPROFILE%\.codex。恢复记录只保存原开关、修改类型和本机代理地址。请勿上传个人配置、凭据或恢复记录。助手不修改 hosts、TUN 或 UWP 豁免，不安装服务。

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


