# KeySkinBridge 单文件更新

## 玩家怎么用

旧版第一次需要手动下载支持更新的 EXE。之后默认每次打开工作台，首帧显示约 3 秒后在后台检查稳定版。持续运行时每 12 小时空闲复查。命令行转换不联网检查，关闭后没有常驻服务。

右上角出现新版号时，点开可看公告、跳过该版、立即更新并重启，或下载后等退出时安装。更新只替换当前启动的 EXE，保留自定义文件名。如果目录不可写，可将验证通过的文件另存到新位置。已有皮肤需要自行重新导出。

- 下载源可选自动、CNB、GitHub，或 [Cloudflare Pages](https://maniabridge.pages.dev/)。客户端内置首次使用的备用地址，后续可通过签名清单切换。
- 网络可选跟随系统、直连或指定 HTTP 代理，例如 `http://127.0.0.1:7890`。自定义代理不接受密码，不会在失败时自行改成直连。
- 自动模式比较可用的有效清单，使用最新版本。能匹配本机 EXE 内容时优先下载增量包，下载或合成失败会尝试其他已配置的来源和完整包。没有可用清单时仍可离线转换。
- 配置和临时更新文件位于 `%LOCALAPPDATA%\KeySkinBridge`。更新不上传皮肤、谱面或回放。设置和暂存文件不需要随软件分发。

## 维护者首次配置

1. 在 Windows 上用有仓库管理权限的账号登录 GitHub CLI。双击 [Configure.cmd](../tools/updates/Configure.cmd)，选 3 可检查 GitHub 和镜像变量是否存在。GitHub 单独工作时无需设置任何镜像令牌。
2. 国内镜像使用 [SlimeTROH/ManiaBridge](https://cnb.cool/SlimeTROH/ManiaBridge)。按 [CNB 访问令牌说明](https://docs.cnb.cool/zh/guide/access-token.html) 创建仅限该仓库的令牌，勾选仓库代码读写和发布读写（`repo-code:rw`、`repo-release:rw`）。选 1，在本地隐藏输入框粘贴。工具验证权限后将令牌保存为 GitHub Actions 的 `CNB_TOKEN`，仓库名存为 `KSB_CNB`。
3. 可选第三条线路。双击 [Configure-Pages.cmd](../tools/updates/Configure-Pages.cmd)，也可以从主菜单选 2。进入 [Cloudflare 控制台](https://dash.cloudflare.com/)，选定账户，按 Ctrl+K 搜索 `Copy account ID` 获取 [账户 ID](https://developers.cloudflare.com/fundamentals/account/find-account-and-zone-ids/)。项目名直接回车使用 `maniabridge`。在 [API 令牌页](https://dash.cloudflare.com/profile/api-tokens) 创建自定义令牌，按 [Pages 权限说明](https://developers.cloudflare.com/pages/how-to/use-direct-upload-with-continuous-integration/) 选择「账户 → Cloudflare Pages → 编辑」，资源只选该账户。仅在本机工具里粘贴令牌。输入 Y 确认后，工具可[新建直接上传项目](https://developers.cloudflare.com/api/resources/pages/subresources/projects/methods/create/)，生产分支为 `main`，并配置 GitHub 变量和 `CLOUDFLARE_API_TOKEN`。切勿指定已有其他内容的站点，工作流将部署整个站点。
4. 私钥和平台令牌都不要提交。客户端只包含 [更新公钥](../src/UpdateKey.txt)。Windows 发布用户的私钥用 DPAPI 加密，保存在 `%LOCALAPPDATA%\KeySkinBridge\Signing\stable.dpapi`。请备份该用户的 Windows 恢复环境，单独复制该文件无法保证另一台机器能解密。原仓库已有公钥时，初始化工具会拒绝悄悄生成替代密钥。私钥丢失后，原客户端无法信任新密钥，需要手动下载安装新版本。

## 制作正式版本

按项目发布约定先更新 `src/Program.cs` 两个版本属性、使用说明、README 和 `docs/release-版本号.md`。构建后只分发同一份 EXE，避免旧包哈希失配。以下命令只运行本地检查和打包，读取公开发行附件，不会新建标签或发布。

```powershell
.\build.ps1
.\tests\verify-update.ps1
python tests/verify-tracks.py outputs/MalodyKeyBridge.exe
.\tools\updates\New-Update.ps1
$version = ([Version](Get-Item .\outputs\MalodyKeyBridge.exe).VersionInfo.FileVersion).ToString(3)
node tools/updates/mirror.mjs verify "outputs/updates/v$version" "v$version"
```

打包工具从 GitHub 取最近三个正式版的原始 EXE。也可以用 `-Previous` 显式传入旧文件路径数组。Windows MSDelta 生成直达新版本的补丁，达到完整 ZIP 大小 70% 的补丁会跳过。工具会重建每条增量路径、解开完整包，核对文件大小和 SHA-256，再写出以下文件。

| 附件 | 用途 |
| --- | --- |
| `MalodyKeyBridge.exe` | 玩家直接下载的单文件 |
| `stable.json` | RSA-SHA256 签名清单，含版本、时效、说明与哈希 |
| `delta-旧文件SHA256.bin` | 精确匹配旧文件的补丁 |
| `update.zip` | 只含 EXE 的完整更新包 |
| `SHA256SUMS.txt` | 手动校验 |

先将代码和 [同步工作流](../.github/workflows/update-mirrors.yml) 合入主分支。将上述目录内所有附件上传到对应 GitHub Release 草稿，正文使用同版本的公告。确认版本和附件无误再发布为 Latest，核对公开下载和校验值。失败重试请复用同一套签名文件，不要换掉已发布版本的 EXE。

发布正式版后，Actions 读取当前 Latest，验证签名与所有附件。配置了 CNB 时，先上传 Release 附件并匿名回读，再更新 `updates` 分支的 `stable.json`。配置了 Pages 时，独立部署相同文件并回读。可在 Actions 手动重跑。未配置的镜像会跳过，普通提交和预发布不会触发推送。当前 Pages 已提供 v2.1.16 的签名清单和原版程序。v2.1.16 的 GitHub Release 没有签名清单，首次同步工作流请等到带签名清单的正式版发布后再运行。

## 故障处理

- 清单有效期 365 天。长期没有新版本时，需要在到期前用同一份 EXE 和同一把私钥续签、更新清单与校验文件，再重跑镜像工作流。客户端拒绝过期、序号回退或同版本 EXE 哈希变化的清单。
- 替换前在本机验证清单、增量包或完整包、最终 EXE 和版本，并等待原进程退出。新版在工作台就绪前退出时恢复旧文件。超时且新版仍在运行时会留下同目录的 `.bak` 备份。更新签名用于客户端验包，Windows 发布者签名另行管理。
- 首次配置未生效时，先运行选项 3 检查变量名称，再查看 Actions 的匿名下载验证结果。切勿在日志、截图或聊天中展示令牌。
