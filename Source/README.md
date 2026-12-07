# Codex Passport 局域网助理

在同一局域网里，AI Passport 可以显示并朗读 Windows 电脑上 Codex 的回合结果。Codex 向你提问时，上下键切换选项，OK 把答案送回发起提问的那次调用。设备只需在首次配对或更改网络时连接 USB。

## 让新电脑的 Codex 代为部署

把完整部署包复制到新电脑并解压，在 Windows 上打开 Codex，粘贴包内的《新电脑部署提示词.txt》。在 Codex 打开的本机输入窗口填写 2.4 GHz Wi-Fi 名称、密码和豆包语音 API Key；Codex 完成服务安装、USB 配网、会话绑定和钩子注册，你在 `/hooks` 中点击信任。重置后的同一台设备直接配对即可，新板首次使用才需要刷写固件。

## 安装与配对

1. 解压完整部署包 `CodexPassport-Deployment.zip`。下面所有命令都在含有 `Install.ps1` 的解压目录内运行。准备带 .NET Framework 4.8 的 64 位 Windows 电脑，安装并登录 Codex 桌面版。在日常用户 PowerShell 运行 `codex --version` 和 `codex queue --help` 检查命令可用，本项目实测 CLI 0.167.2。把可信的家庭或办公网络设为 Windows「专用网络」。设备使用 2.4 GHz Wi-Fi，电脑可用网线连同一路由器。新电脑首次使用豆包须在这台电脑配置自己的 Key，详见下文。
2. 在解压目录的**管理员 PowerShell** 中运行 `./Install.ps1`。脚本把程序装到 Program Files，注册自动启动的 CodexPassport 服务，并仅为专用网络的本地子网开放 TCP 48321。服务首次启动使用本机生成的配对密钥和证书。
3. 回到**平时运行 Codex 的 Windows 用户**，在解压目录执行 `./Connect-Codex.ps1`。打开新 Codex 会话，在 `/hooks` 中检查并信任四项 Codex Passport 钩子。脚本保留其他 MCP 和钩子，更新原有钩子文件时在同目录留备份。若管理员和日常用户是不同账号，先在日常账号运行 `whoami /user`，首次安装时传 `-UserSid <日常用户的 SID>`。
4. 全新 Passport 先完成下一节的 USB 刷写。已运行本版固件的 Passport 可以直接配对。从旧版升级五档语速和重置功能时，电脑需更新服务，设备需更新应用固件。保持 USB 数据线连接，关闭占用串口的监视器。在解压目录的管理员 PowerShell 运行下例，把 `COM3` 换成设备的实际端口。脚本选取带默认网关的网卡，多网卡电脑可追加 `-ComputerIP 192.168.1.25` 指定同一局域网的地址。

~~~powershell
./Pair-Web.ps1 -Port COM3
~~~

5. 用电脑或同一专用局域网内的手机打开通行证显示的 HTTPS 地址。核对屏幕上的六位配网码，填入 2.4 GHz Wi-Fi 名称和密码。临时证书的 SHA-256 指纹显示在电脑终端，输入密码前可与浏览器证书指纹核对。已有受信证书且覆盖电脑 IP 时，可传入 `-CertificateThumbprint`。网页限时五分钟，五次配网码错误后关闭。收到设备的 USB 写入回执后页面提示成功，设备重启后的“已连接”才表示局域网连接成功。USB 命令行入口 `./Pair.ps1 -Port COM3 -ComputerIP 192.168.1.25 -Ssid '网络名称'` 也可用。

若 PowerShell 提示「禁止运行脚本」，可在当前终端运行 `Set-ExecutionPolicy -Scope Process RemoteSigned`。对于从浏览器下载且来源已确认的部署包，可先在 ZIP 的文件属性勾选「解除锁定」，再解压。电脑需安装简体中文语音才能使用本机中文朗读。

### 给全新的 Passport 刷写固件

完整部署包包含 `Flash-NewPassport.ps1`、`firmware/FoloToy-AI-Passport-full.bin` 和校验清单。新设备刷写工具使用 64 位 Python 3.11，安装 Python 时启用 Windows 的 `py` 启动器。第一次在这台电脑刷机时，运行下列两行准备独立的工具环境，安装过程需要联网。

~~~powershell
py -3.11 -m venv .flash-tools
.\.flash-tools\Scripts\python.exe -m pip install esptool==4.13.0
~~~

通过 USB 连接一台新设备，在设备管理器的「端口（COM 和 LPT）」中核对插拔前后出现的端口。下例假定为 `COM3`。第一行只校验固件并预览操作，第二行执行刷写。

~~~powershell
.\Flash-NewPassport.ps1 -Port COM3 -WhatIf
.\Flash-NewPassport.ps1 -Port COM3
~~~

脚本仅支持本项目的 ESP32-C3、8 MB Passport，在 `0x0` 写入合并镜像。此步骤会覆盖合并镜像范围内的旧设置，已有配对的设备升级本版时应保留 NVS，仅更新 factory 应用。看到校验成功并重启后，回到上面的第 4 步运行网页配网。相同电脑换一台新 Passport 时，只需给新板刷写、配对。多台同时在线共用同一个收件箱。

### 检查安装

在 PowerShell 运行 `Get-Service CodexPassport`，状态应为 `Running`。保持日常用户的 Codex 桌面打开，在希望绑定的对话中输入「请只回复：部署成功」。设备应显示「回合完成」，响一声并朗读「部署成功」。再长按 OK 录一条短回复，确认后检查同一对话是否收到。双击 OK 可调整亮度、音量和朗读速度。

## 在设备上使用

| 操作 | 结果 |
| --- | --- |
| 双击 OK | 待机页和消息页底部显示「双击 OK 进入设置」，设置页底部显示「双击 OK 退出设置」。短按 OK 依次选中亮度、音量、朗读速度、朗读内容和重置设备。亮度 10%–100%、音量 0%–100%，每次调整 10 个百分点。朗读速度有 100%、150%、200%、250%、300% 五档，默认 100% 为原来的语速。设置约半秒后自动保存，重启后沿用。调速从下一段朗读或重播起生效，提示音始终按原速播放。全新设备首次使用时亮度为 100%、音量为 30%。 |
| 朗读内容 | 上键选「是」，下键选「否」。选择「否」时，新的 Codex 消息、选择题和语音识别稿各响一声短音，屏幕照常显示文字和选项。音量为 0% 时静音。普通重启保留选择，重置设备后恢复「是」。 |
| 重置设备 | 双击 OK 打开设置，短按 OK 选到「重置设备」，按上键进入确认页。长按 OK 确认，短按 OK 返回。重置清除本机 Wi-Fi、配对凭证、个性设置和内存中的消息。设备重启回到「请通过 USB 配对」，亮度恢复到 100%，音量设为 90%，朗读速度恢复到 100%，「朗读内容」恢复为「是」。旧电脑的 Codex 对话、助理缓存与配置均保留。 |
| 收到回合完成通知 | 开启朗读时，先听到一声约 0.18 秒的清脆提示音，随后朗读回复。长回复分段时仅在开头响一次。长按上键重播正文，上下键滚动，短按 OK 收起。提示音和朗读共用设置页中的音量。 |
| 主动留言或语音回复 | 在待机页或完成卡上长按 OK，麦克风开始采音约半秒后会响一声短音，此时开始说中文；静音时看「正在录音」提示，说完松开。每段最长 30 秒。核对文字后短按 OK 发送，也可以长按重录或选择「取消留言」。确认发送或回答选择题后，设备安静地显示「正在等待 Codex 回应」。此前的通知自动收起，新回复到达时显示，并按「朗读内容」的设置播放。若仍有待答问题，短按 OK 可查看。 |
| 收到选择题 | 上下选择 2–5 个选项之一，短按 OK 将选项交回发起提问的调用。长按下键在正文阅读和选项间切换。普通提问等待 50 秒。 |
| 收到权限请求 | 默认“回电脑审阅”。可拒绝本次请求。仅当请求内容可完整传送时，才会提供“允许本次”。 |

Windows 默认使用本机简体中文识别和语音合成，也支持下文的豆包转写。请安装 Windows 中文（简体）语音功能。设备显示最多 1,250 个 UTF-8 字节的正文预览，电脑为播报保留完整正文。

在 Stop 钩子的 40 秒等待期内，确认的语音可直接续接当前回合。待机留言和超时后的回复由 Windows 用户的 MCP 进程按项目目录与绑定的会话 UUID 加入 Codex 消息队列。请保持桌面 Codex 和 MCP 运行，使用支持 `thread/queue/add` 的本机 Codex 版本。服务保留已入队的草稿，直到从原会话历史核对到同一条消息的编号和正文。投递状态不明时，设备提供核对后重试的选项。

待机留言发送到绑定的对话，屏幕来源行显示项目和会话编号前八位。首次使用时，服务从可信的用户提交或完成钩子绑定会话。需要切换时，可在 Windows 普通用户终端运行安装目录中的 `CodexPassport.exe bind-voice <目标会话UUID> <项目目录>`。绑定在服务重启后保留。

## 豆包中文转写

安装后可在管理员 PowerShell 中运行安装目录的 `Set-SpeechProvider.ps1`，按提示输入豆包语音 API Key。密钥由 Windows DPAPI 加密，存放在服务的受限目录。下一次松开 OK 时，服务会将该段录音通过 TLS 发送到火山引擎的一句话识别接口，使用普通话、16 kHz 单声道 PCM 和模型 2.0 小时版。转写先显示在设备上，确认后才发送到绑定的 Codex 会话。运行 `Set-SpeechProvider.ps1 -Local` 可恢复 Windows 本地识别。设备的播报仍由 Windows 合成。

## 实现与验证

固件复用原项目屏幕、三键、音频 BSP，使用独立的 LVGL 卡片界面。Windows 程序同时提供系统服务和 Codex stdio MCP 入口。两者使用按 Windows 用户授权的本机命名管道。设备端通过 USB 写入证书和配对密钥，随后通过 TLS 1.2 在局域网交换消息和音频。Codex 本身的模型连接沿用用户已有设置。

- `passport_hook` 处理 UserPromptSubmit、Stop、PermissionRequest、Interrupt。Stop 表示本回合结束。需要单独报告构建失败、阻塞或提醒时，使用 `passport_notify`。
- `passport_ask` 等待一条带唯一 ID 的回复。每条回复只关联自己的请求。过期、取消、越界或重复提交不能替另一条卡片作答。
- 项目验证命令为 `./tools/validate.sh`，要求激活 ESP-IDF 5.5.3。Windows 服务使用 `./windows/Build.ps1` 构建，然后运行 `python tests/test_passport_bridge.py`。该测试使用隔离目录和回环网络，无需安装系统服务或连接硬件。字体覆盖可单独运行 `python tests/test_passport_font.py`。
- 界面字体由 Noto Sans CJK SC Regular 和 lv_font_conv 1.5.2 生成。随源码附 SIL Open Font License。非常用汉字扩展区和 emoji 可能显示占位符。构建产物目录中的 full.bin 包含启动程序、分区表和 factory 应用，对应 ESP32-C3、8 MB Flash，起始地址为 **0x0**。写入合并镜像可能重置 Wi-Fi、配对与其他 NVS 设置。

## 实机验收

配对后先在 Codex 发起「请用 passport_ask 问我选择甲还是乙」，在设备选乙，检查同一会话收到乙。再让两个会话分别提问，分别作答。让 Codex 输出一段长回复，听到末句后长按 OK 录中文，核对草稿并确认原会话收到原文。双击 OK 切换到朗读速度，用上键依次试听 150%、200%、250%、300%，用下键返回 100%。退出并重启后检查亮度、音量与语速设置。最后检查 USB 拔除后的运行、中文长句分页、声音和重播，临时关闭 Wi-Fi 后恢复连接，再重启设备检查配对保留。

卸载时，在日常用户 PowerShell 执行 `./Connect-Codex.ps1 -Remove`，再在管理员 PowerShell 执行 `./Uninstall.ps1`。卸载后原配对记录保留在 ProgramData 的 CodexPassport 目录。
