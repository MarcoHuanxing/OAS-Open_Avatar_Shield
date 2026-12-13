# OpenAvatarShield (`v1.0.0`)

**一款简单、轻量、不改原模型的 VRChat 模型防盗保护插件（MIT 开源，支持 NDMF + lilToon）。**

不用懂复杂的着色器代码，零额外显存开销，就能给你的 VRChat 模型加上「离线解包打不开、倒回原版 lilToon 抠不出贴图、进游戏自动解锁」的保护。

---

## 它能帮你做什么？

- **防离线解包偷模型**：解锁密钥只保存在你自己电脑的加密文件里，**绝不写进上传的 `.vrca` 文件**。别人就算离线拿到模型包，看到的也只是一团炸开的刺猬（或一个默认机器人）。
- **每个模型独立 `avtr_` 加盐**：把 VRChat 官方分配的 `avtr_` 蓝图 ID 一起混入加密盐值。新模型首次上传时会自动发一个极小空壳包拿到官方 `avtr_` ID，第二次上传再正式加密，避免密钥复用导致连带泄露。
- **原版 `lilToon` 零手改适配 + 防倒回抠贴图**：平时照常做原版 `lilToon` 材质，构建时插件在内存中自动无损替换；可选开启 **贴图分块加密 + 槽位隔离 + UV 加密 + 材质参数混淆**，就算有人强行把材质切回原版 `lilToon`，也只能看到一张 16×16 占位噪点图。
- **极低性能开销**：**0 张 CRT、0 张 LUT 贴图、0 KB 额外显存**，不破坏原版骨骼、表情和 MMD 舞蹈。
- **可选「替代模型 + 浮动进度条」展示（仅 +1 bit）**：未解锁时可隐藏真身，自动展示 VRC 默认机器人或自定义人形替代模型（自动通过 **Modular Avatar Merge Armature** 合并骨骼跟随动作，未装 MA 时自动回退内置人形骨骼合并）；收到 **1-bit Bool** 解锁信号后由内置进度条动画平滑推满再切回真身。
- **可选「仅好友可见」守卫**：Windows 桌面助手可监听房间进出日志，陌生人进房自动上锁（炸刺或切回机器人），好友房自动解锁。
- **可选「棍木」整活混淆**：把模型里非必要的物体名、动画层名、状态名、表情键名、网格和材质名全部替换成「棍木棍木...」，同时自动保留 MMD、口型（Viseme）、眨眼和骨骼不出错。

---

## 三步快速上手

### 第一步：通过 ALCOM / VCC 添加存储库安装并设口令
1. **添加 VPM 存储库**（任选一种方式）：
   - **一键添加**：点击 [**一键添加到 ALCOM / VCC**]([vcc://vpm/addRepo?url=https://marcohuanxing.github.io/OAS-Open_Avatar_Shield/index.json](https://marcohuanxing.github.io/OAS-Open_Avatar_Shield/))
   - **手动添加**：打开 **ALCOM** 或 **VRChat Creator Companion (VCC)**，进入 `Settings -> Packages -> Add Repository`（ALCOM 为「设置 → 存储库 → 添加存储库」），粘贴下方地址并确认：
     ```text
     https://marcohuanxing.github.io/OAS-Open_Avatar_Shield/index.json
     ```
2. 在你的 VRChat Avatar 项目中点击 **管理项目（Manage Project）**，找到 **`OpenAvatarShield`** 点击 `+` 安装（会自动拉取所需依赖 `NDMF >= 1.6.0`）。
   - *（本地离线开发备用：也可在 Unity `Window -> Package Manager -> + -> Add package from disk...` 选择本仓库里的 [package.json](package.json)。）*
3. 打开 Unity，选中你的 Avatar 根节点，点击 `Add Component`，添加 **`OpenAvatarShield/Avatar Shield Config`**。
4. 在 Inspector 的 **「本地密钥库口令」** 密码框里输入一个你自己记住的密码（只存在本机，不会写进场景或上传包）。
5. 如果模型用了原版 **`lilToon`**，点一下 Inspector 上方的 **「生成 / 刷新 lilToon 附带着色器」**，看到 Console 提示 `编译错误=0, 缺属性=0` 即可。

### 第二步：上传模型（新模型自动两步拿到 `avtr_` 加盐）
- **如果是已经上传过的老模型**（`PipelineManager` 里已经有 `avtr_xxxx`）：直接点 VRChat SDK 的 **`Build & Publish`** 上传即可，密钥会自动加密写入 `OpenAvatarShieldVault/vault.oas.json`。
- **如果是从未上传过的新模型**（`PipelineManager` 里还没有 `avtr_` ID）：
  1. 第一次点 **`Build & Publish`**：插件会自动打包一个**不含任何真实模型资产的极小空壳占位包**上传，向 VRChat 申请正式 `avtr_` ID；
  2. 上传完成弹窗提示拿到 `avtr_` ID 后，**再点一次 `Build & Publish`**：插件会自动用这个 `avtr_` ID 加盐，加密上传你的完整模型。

### 第三步：打开 Windows OSC 助手，进游戏自动解锁
1. 在 VRChat 游戏内打开圆盘菜单开启 **OSC**（`Options -> OSC -> Enabled`）。
2. 在电脑上运行 OSC 解锁助手（任选其一）：
   - **直接运行**：双击 [`Companion/启动OSC助手.bat`](Companion/%E5%90%AF%E5%8A%A8OSC%E5%8A%A9%E6%89%8B.bat)（首次运行会自动安装轻量化现代界面库，离线会自动打开本地现代网页窗口）。
   - **打包成独立 `.exe`（推荐发给自己/常驻桌面）**：双击 [`Companion/打包为EXE.bat`](Companion/%E6%89%93%E5%8C%85%E4%B8%BAEXE.bat)，几秒钟后就会生成单文件 [`Companion/dist/OpenAvatarShield_OSC.exe`](Companion/build_exe.py)，以后直接双击 `.exe` 即可，不再依赖命令行窗口（也可通过仓库 GitHub Actions 直接下载自动构建好的 `.exe`）。
3. 在助手里选择 `vault.oas.json`、输入第一步设置的口令并点击 **「解锁密钥库」**，然后点击 **「启动 OSC 服务」**。进游戏切到对应模型时，助手会自动校验蓝图 ID 并解锁！

---

## 常见问题（FAQ）

- **Q：我在 Unity 里按 Play 测试，为什么模型还是炸开的？**
  - A：为了防止忘记锁死，默认在 Play Mode 也展示未解锁状态。如果想在 Unity 里直接预览解锁后的平滑效果，在 Inspector 勾选 **「允许 Play Mode 本地预览解锁」** 再按 Play 即可（正式上传 VRChat 时强制锁定为 0，绝不会把密钥打进包里）。
- **Q：我在公共房不想让陌生人看到模型怎么办？**
  - A：可以直接在桌面助手里点 **「一键上锁」**，或者在 **「好友守卫」** 页面导入好友列表并开启「仅好友可见自动上锁」。
- **Q：同步参数占多少位？会不会超 256 bits？**
  - A：默认同步直传模式占 **64 / 256 bits**（开启替代模型 + 内置浮动进度条仅需 **65 / 256 bits**，1-bit Bool 触发）；如果你的模型饰品特别多、参数预算紧张，可以切到 `feat/async-20bit-sync` 分支体验 **20 / 256 bits 异步时分复用模式**（省下 44 bits）。

---

## 进阶技术文档（开发者 / 架构细节）

如果你想了解底层密码学设计、骨骼缩放补偿数学、0-CRT 贴图与材质防回退原理、lilToon `.lilcontainer` 钩子机制与安全边界，请阅读 `docx/` 目录：

- [系统架构与密码学原理 (`docx/ARCHITECTURE.md`)](docx/ARCHITECTURE.md)
- [lilToon 自动附带与自定义着色器接入 (`docx/LILTOON_AND_SHADERS.md`)](docx/LILTOON_AND_SHADERS.md)
- [20-bit 异步时分复用同步协议 (`docx/ASYNC_20BIT_PROTOCOL.md`)](docx/ASYNC_20BIT_PROTOCOL.md)

---

## AI 辅助开发声明

本项目（包括架构设计、C# NDMF 插件、HLSL 着色器、Python OSC 桌面助手、自动化测试脚本及技术文档）在开发过程中广泛使用了 AI 辅助编程与审查，并经过了自动化数学/协议回环测试及 Unity / VRChat 实际环境验证。使用前请先备份原工程，并按需审查源码。

---

## License

[MIT License](LICENSE)
