#requires -Version 5.1
[CmdletBinding()]
param([ValidateSet('Menu','CNB','Pages','Check')][string]$Mode='Menu')
$ErrorActionPreference='Stop'
[Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12
$repo='SlimeTROH/KeySkinBridge'
$mirror='SlimeTROH/ManiaBridge'
if(!(Get-Command gh -ErrorAction SilentlyContinue)){throw '请先安装 GitHub CLI 并执行 gh auth login。'}
$auth=gh repo view $repo --json viewerPermission --jq .viewerPermission
if($LASTEXITCODE -or $auth -ne 'ADMIN'){throw "当前 GitHub 账号没有 $repo 的管理权限。"}
function Save-RepositorySecret([string]$Name,[string]$Value) {
    $Value | gh secret set $Name --repo $repo
    if($LASTEXITCODE){throw "未能写入 GitHub Secret $Name"}
}
function Save-RepositoryVariable([string]$Name,[string]$Value) {
    gh variable set $Name --repo $repo --body $Value
    if($LASTEXITCODE){throw "未能设置 GitHub 变量 $Name"}
}
function Read-PrivateValue([string]$Prompt) {
    $secure=Read-Host -Prompt $Prompt -AsSecureString
    $ptr=[Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    try { [Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr).Trim() }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr);$secure.Dispose() }
}
function Test-Settings {
    $names=@(gh secret list --repo $repo --json name --jq '.[].name')
    if($LASTEXITCODE){throw '无法读取仓库配置名称。'}
    $vars=@(gh variable list --repo $repo --json name --jq '.[].name')
    if($LASTEXITCODE){throw '无法读取仓库变量名称。'}
    $cnb=$names -contains 'CNB_TOKEN' -and $vars -contains 'KSB_CNB'
    $pages=$names -contains 'CLOUDFLARE_API_TOKEN' -and $vars -contains 'KSB_PAGES' -and $vars -contains 'KSB_PAGES_HOST' -and $vars -contains 'CLOUDFLARE_ACCOUNT_ID'
    Write-Host "GitHub 已连接 $repo。CNB 配置存在 $cnb。Pages 配置存在 $pages。"
    Write-Host '这里只检查名称。实际同步后还会匿名回读文件并校验。'
}
Write-Host "KeySkinBridge  ·  更新发布配置"
Write-Host "GitHub  $repo"
Write-Host "CNB     $mirror"
if($Mode -eq 'Menu') {
    Write-Host '1  配置国内镜像 CNB     2  配置 Cloudflare Pages     3  查看状态'
    $choice=Read-Host '请选择，回车默认 1'
    $Mode=if ($choice -eq '2'){'Pages'}elseif($choice -eq '3'){'Check'}elseif(!$choice -or $choice -eq '1'){'CNB'}else{throw '没有此选项。'}
}
if($Mode -ne 'Check'){
    Write-Host '令牌只用于本次验证并写入 GitHub Actions Secrets。输入不会回显，请勿发给其他人。'
    try {
        if($Mode -eq 'CNB'){
            Write-Host "在 CNB 个人设置 → 访问令牌中选择 $mirror，只勾选仓库代码读写和发布读写。"
            $token=Read-PrivateValue '粘贴 CNB 访问令牌'
            $headers=@{Authorization="Bearer $token";Accept='application/vnd.cnb.api+json'}
            try {
                $info=Invoke-RestMethod -Uri 'https://api.cnb.cool/user/whoami' -Headers $headers -MaximumRedirection 0 -TimeoutSec 15
                if($info.resource.range -ne 'select' -or $info.resource.type -ne 'repo' -or !$info.resource.path -or $info.resource.path.Trim('/') -ne $mirror){throw "请创建仅授权给 $mirror 的仓库令牌。"}
                foreach($scope in 'repo-code:rw','repo-release:rw'){
                    if($info.scopes -notcontains $scope){throw "令牌缺少 $scope 权限。"}
                }
                $null=Invoke-RestMethod -Uri "https://api.cnb.cool/$mirror/-/releases?page=1&page_size=1" -Headers $headers -MaximumRedirection 0 -TimeoutSec 15
            }catch{throw ('CNB 验证失败，请确认令牌、仓库和代码与发布读写权限。'+$_.Exception.Message)}
            Save-RepositorySecret 'CNB_TOKEN' $token
            Save-RepositoryVariable 'KSB_CNB' $mirror
            Write-Host '国内通道配置已保存，工作流将在正式发布时初始化 updates 分支并上传附件。'
        }else{
            Write-Host '1. 在 https://dash.cloudflare.com/ 选择账户，按 Ctrl+K 搜索 Copy account ID 并复制。'
            Write-Host '2. 在 https://dash.cloudflare.com/profile/api-tokens 创建自定义令牌。'
            Write-Host '   权限选 账户 > Cloudflare Pages > 编辑，资源只选上面的账户。不要使用 Global API Key。'
            Write-Host '3. 没有站点也能继续。将使用专门的 Pages 项目，已有项目会先让你确认。'
            while($true){
                $rawAccount=(Read-Host '账户 ID（32 位），也可直接粘贴登录后 https://dash.cloudflare.com/ 开头的账户主页网址').Trim().Trim('"').Trim()
                if(!$rawAccount){Write-Host '已取消。';return}
                if($rawAccount -match '^(?:https://dash\.cloudflare\.com/)?([0-9a-f]{32})(?:[/?#].*)?$'){
                    $account=$Matches[1].ToLowerInvariant()
                    $rawAccount=$null
                    break
                }
                Write-Host '账户 ID 应为 32 位十六进制字符。请在控制台按 Ctrl+K 搜索 Copy account ID。这里不要粘贴令牌、邮箱或区域 ID。' -ForegroundColor Yellow
                Write-Host '重新输入即可，留空回车退出。'
            }
            while($true){
                $project=(Read-Host 'Pages 项目名，例如 maniabridge，直接回车使用 maniabridge').Trim().ToLowerInvariant()
                if(!$project){$project='maniabridge'}
                if($project -cmatch '^[a-z0-9](?:[a-z0-9-]{0,56}[a-z0-9])?$'){break}
                Write-Host '项目名长度为 1–58 位，请使用英文字母、数字和短横线，两端不能是短横线。例如 maniabridge。' -ForegroundColor Yellow
            }
            $token=Read-PrivateValue '粘贴 Cloudflare API 令牌（隐藏输入）'
            if(!$token -or $token -match '\s'){throw '请输入有效的 API 令牌。'}
            $headers=@{Authorization="Bearer $token"}
            $projects="https://api.cloudflare.com/client/v4/accounts/$account/pages/projects"
            $reply=$null
            try {
                $reply=Invoke-RestMethod -Uri "$projects/$project" -Headers $headers -MaximumRedirection 0 -TimeoutSec 15
            }catch{
                $status=[int]$_.Exception.Response.StatusCode
                if($status -in 401,403){throw '该令牌无法访问此账户的 Pages。请确认账户 ID 与令牌所选账户相同，Cloudflare Pages 权限为 Edit。'}
                if($status -ne 404){throw "无法读取 Pages 项目（HTTP $status）。请检查网络和系统代理。"}
            }
            if($null -eq $reply){
                if((Read-Host "未找到项目。在该账户新建 $project 并配置到 GitHub 吗？输入 Y 继续") -ne 'Y'){return}
                $create=@{name=$project; production_branch='main'} | ConvertTo-Json -Compress
                try {
                    $reply=Invoke-RestMethod -Uri $projects -Method Post -Headers $headers -Body $create -ContentType 'application/json' -MaximumRedirection 0 -TimeoutSec 30
                }catch{throw '创建失败。请检查账户 ID、Pages 编辑权限或换一个项目名。'}
            }else{
                if($reply.result.source.type){throw '此项目已经绑定 Git。请另选一个独立的直接上传项目。'}
                if((Read-Host "已存在 $project。以后的发布会覆盖该站点的全部内容。确认它专用于更新请输 Y") -ne 'Y'){return}
            }
            $hostname=$reply.result.subdomain
            if(!$reply.success -or $reply.result.name -cne $project -or $hostname -cnotmatch '^[a-z0-9][a-z0-9-]{0,62}\.pages\.dev$'){throw '无法核对 Pages 项目域名。'}
            if($reply.result.production_branch -cne 'main'){throw '项目的生产分支需要设置为 main。'}
            Save-RepositorySecret 'CLOUDFLARE_API_TOKEN' $token
            Save-RepositoryVariable 'CLOUDFLARE_ACCOUNT_ID' $account
            Save-RepositoryVariable 'KSB_PAGES' $project
            Save-RepositoryVariable 'KSB_PAGES_HOST' $hostname
            $homeDir=New-Item -ItemType Directory -Force -Path "$env:LOCALAPPDATA\KeySkinBridge\Signing"
            [IO.File]::WriteAllText((Join-Path $homeDir.FullName 'pages.txt'),$hostname,[Text.Encoding]::ASCII)
            Write-Host "已配置 https://$hostname 。下次打包会自动签入发布清单。"
        }
    } finally {$token=$null;$headers=$null}
}
Test-Settings
