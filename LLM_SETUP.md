# 联网大模型配置

程序支持本地证据模式以及 OpenAI、Claude、DeepSeek、Grok、Kimi。API 密钥可在“基金看板助手 → 配置 API Key”中设置，也可由后端进程从 Windows 环境变量读取。密钥不会进入本地持仓数据或模型请求正文。

## 页面配置

1. 打开“基金研究”页面，在“基金看板助手”右上角点击“配置 API Key”。
2. 选择服务商，输入密钥后点击“保存页面密钥”。
3. 页面不会显示或预填已保存的密钥原文，只显示配置状态；可随时替换或删除。

页面密钥使用 ASP.NET Core Data Protection 加密，保护密钥环再由当前 Windows 用户的 DPAPI 保护，文件保存在程序的 `Data` 目录。若同时存在页面密钥和环境变量，环境变量优先。

## 必需变量

| 模型服务 | API 密钥变量 | 可选模型变量 | 可选接口变量 |
| --- | --- | --- | --- |
| OpenAI / ChatGPT | `OPENAI_API_KEY` | `OPENAI_MODEL` | `OPENAI_API_URL` |
| Anthropic / Claude | `ANTHROPIC_API_KEY` | `ANTHROPIC_MODEL` | `ANTHROPIC_API_URL` |
| DeepSeek | `DEEPSEEK_API_KEY` | `DEEPSEEK_MODEL` | `DEEPSEEK_API_URL` |
| xAI / Grok | `XAI_API_KEY` | `XAI_MODEL` | `XAI_API_URL` |
| Kimi / Moonshot | `MOONSHOT_API_KEY` | `MOONSHOT_MODEL` | `MOONSHOT_API_URL` |

只需配置准备使用的供应商。可以在 Windows“编辑账户的环境变量”界面中新建变量，或在 PowerShell 中为当前用户设置：

```powershell
[Environment]::SetEnvironmentVariable('OPENAI_API_KEY', '你的密钥', 'User')
[Environment]::SetEnvironmentVariable('OPENAI_MODEL', '你的模型名称', 'User')
```

环境变量设置后关闭并重新打开基金看板。页面保存的密钥无需重启，模型下拉框会立即启用对应供应商；未配置的供应商仍会显示，但不可选择。

## 安全边界

- 密钥不会通过 `/api/assistant/providers` 返回给浏览器，设置接口也不会回传密钥。
- 发送给模型的内容仅包含当前基金代码、名称、公开行情或净值、风险指标、结构化报告和用户问题。
- 不发送持仓份额、成本、交易密码或支付信息。
- 联网模型回答可能出错，只用于研究辅助，不构成投资建议或自动交易指令。
