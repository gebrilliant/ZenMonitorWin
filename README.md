# ZenMonitor Win

Windows 托盘版 AI 用量监控 —— 把各家 AI 服务的**配额、余额与消耗**实时放进系统托盘，一眼掌握，不占任务栏、不占窗口。

参考 macOS 开源项目 [Zenmonitor](https://github.com/jianxing-chen/zenmonitor)（MIT 协议）的功能设计与各平台用量端点实证实现，用 C# / WPF 重写的 Windows 原生版本，无第三方依赖。

## 使用

1. 双击 `ZenMonitorWin.exe`（需要已安装 .NET 8 桌面运行时，Win11 一般可通过 Windows Update 自动获取；本机已具备）。
2. 图标常驻右下角托盘（量柱图标，颜色随最紧张源的水位蓝→橙→红变化）。
3. **左键点击托盘图标**弹出卡片面板；点击面板外任意处自动隐藏。
4. 右键托盘图标：打开面板 / 立即刷新 / 设置 / 开机自启 / 退出。
5. 首次使用点击面板底部「设置」，填入对应服务的 API Key 即自动启用该源。

## 支持的监控源（7 家）

| 源 | 类型 | 监控内容 | 凭据获取 |
|---|---|---|---|
| Zenmux | 配额 | 5H/7D 双窗口、月度上限、汇率、7 天预测 | Management Key · zenmux.ai/platform/management |
| DeepSeek | 余额 | 余额（赠金/充值）、今日用量（本地差值推算） | API Key · platform.deepseek.com/api_keys |
| Kimi Code | 配额 | 5H 滚动频控 + 7D 周额度 | API Key · kimi.com/code/console |
| 智谱 GLM | 配额 | Coding Plan 5H + 周限额（国内/国际版切换） | bigmodel.cn / z.ai（两版 Key 不通用） |
| OpenCode Go | 配额 | 5H/7D/1M 三窗口 + 精确重置时间 | API Key · opencode.ai/auth |
| StepFun Step Plan | 配额 | 月度 Credit 月池 + 加油包（国内/海外站切换） | platform.stepfun.com/step-plan |
| Tavily | 配额 | 月度 Credits + 端点消耗明细（内置 60s 节流） | API Key · app.tavily.com |

暂不支持：火山方舟（需 IAM AK/SK V4 签名）、千问 Token Plan（需阿里云 ACS3 签名），后续版本可加。

## 自定义 API（任意接口都能接）

设置 → 底部「自定义 API」→「＋ 添加」，可接入任何返回 JSON 的 HTTP 接口（GET / POST），数量不限：

1. **名称 / URL / 请求方法**：卡片标题、接口地址；选 POST 时填 JSON 请求体（如 `{"pageNum":1,"pageSize":20}`）。
2. **认证方式**：Bearer（`Authorization: Bearer Key`）/ 裸 Key / 自定义 Header（如 `X-API-Key`，或填 `Cookie` 接登录会话型接口）/ 无认证。
3. **展示类型**：
   - 配额型：指定百分比字段路径，可选字段值范围 0~100 或 0~1；**接口没有百分比字段时，填「上限 + 已用」或「上限 + 剩余量」即可自动推导百分比**（已用 = 上限 − 剩余）；可选重置时间路径（ISO8601 / epoch 秒 / 毫秒自动识别）、不限量标志路径（值为 true 时显示「不限量」）、窗口标签与时长。
   - 余额型：指定余额字段路径与货币符号。
4. **字段路径写法**：点号取字段、`[n]` 取数组下标、`[key=value]` 按字段值选数组元素，例如 `data.list[websiteProdName=Xing4.1-Preview].balanceValue`。**过滤匹配到多个元素时，数值字段自动求和**——同名多个资源包会合并成总额度（过滤值里含点号也没问题）。
5. **测试请求**：保存前实际请求一次（POST 同样支持）并显示解析结果，路径写错立刻能看到。
6. 自定义源与内置源一样享受刷新倍率、三档预警、缓存、托盘摘要；Key/Cookie 同样 DPAPI 加密只存本机。

## 天翼AI开放平台（已预配置）

天翼AI控制台（console.teleai.com.cn）**没有公开的按 API Key 查额度接口**，资源包余量走登录会话（httpOnly Cookie）。已预配置好「天翼AI·Xing4.1-Preview」源，只需补一次 Cookie：

1. 浏览器打开 `https://console.teleai.com.cn/resource/list` 并登录。
2. `F12` → Network → 刷新 → 点任意 `teleai-api/...` 请求 → Request Headers → 复制 `Cookie:` 后的整段值。
3. 软件设置 → 自定义 API →「天翼AI·Xing4.1-Preview」→ 编辑 → 把 Cookie 粘进「密钥 / Cookie」框 → 测试请求 → 确定 → 保存并刷新。

预配置参数：`POST .../teleai-api/console/assets/queryProdSpecInstsForOpp`，请求体 `{"pageNum":1,"pageSize":20}`，认证 Header `Cookie`；上限 `data.list[websiteProdName=Xing4.1-Preview].balanceInit`、剩余 `...balanceValue`，单位「百万Tokens」。Xing4.1-Preview 名下多个资源包（如 100M + 1000M 免费包）会**自动求和合并成总额度**显示。

- **换监控别的模型/资源包**：把路径里的 `Xing4.1-Preview` 改成对应 `websiteProdName`（如 `TeleChat3-438B-A24B`、`Xing-VL2.0`、`TeleOCR-Parse`），或复制一个新源；同名多包同样自动合并。
- **会话过期**：Cookie 失效后卡片会报鉴权失败，重新按上面步骤复制一次即可。

## 功能细节

- **供应商管理**：设置里每个源（内置 + 自定义）都有「显示」开关——取消勾选即隐藏，面板、托盘摘要与刷新调度全部跳过，设置卡片变淡便于识别；内置源隐藏等效删除、随时可恢复，自定义源还可彻底删除。隐藏期间停止刷新并清理该源缓存，重新显示后自动拉取。
- **统一刷新调度**：全局间隔 30s~5m，每源可设 ×1/×2/×4/×10 倍率；打开面板即时拉取。
- **进度条三档预警**：<80% 蓝、80~95% 橙、≥95% 红；额度打满标「已暂停」。
- **时间进度三角**：进度条下方三角标记当前时间进度，消耗快慢一眼可见。
- **7 天预测阴影**：Zenmux 7D 条叠加「5H 用满后 7D 将到达的位置」半透明预测。
- **DeepSeek 今日用量**：以当日首次采样余额为基线做差值推算，充值自动重置基线；仅统计运行期间消耗（如实标注「自 HH:mm 起」）。
- **本地优先**：API Key 经 Windows DPAPI 加密后只存本机（`%APPDATA%\ZenMonitorWin\`），不上传任何服务器。
- **原始响应缓存**：重启后首次打开面板即有上次数据。
- **单实例**：重复启动自动退出。

## 从源码构建

```powershell
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```

需要 .NET 8 SDK。运行时仅需 .NET 8 Desktop Runtime（框架依赖部署，exe 约 1MB）。

## 致谢与协议

- 端点与字段形态参考 [jianxing-chen/zenmonitor](https://github.com/jianxing-chen/zenmonitor)（MIT）及其致谢的 cc-switch / token-monitor / glm-usage 等社区实证实现。
- 本项目同样以 MIT 协议发布。品牌名称仅用于源标识展示，版权归各平台所有。