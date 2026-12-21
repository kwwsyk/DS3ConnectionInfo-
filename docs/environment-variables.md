# 环境变量配置说明

适用于包含联机日志与 Steam 查询功能的 DS3ConnectionInfo 版本（PR #2 合并后）。以下配置均为可选项；不进行任何配置，软件也可以正常运行。

## 1. 配置项目一览

| 环境变量名 | 可配置值 | 未配置时的行为 | 功能 |
| --- | --- | --- | --- |
| `DS3_CONNECTION_LOG` | `1`（启用）、`0`（关闭） | 启用 | 控制联机日志文件的生成与更新。仅值为 `0` 时关闭，其他值均启用。 |
| `DS3_LOG_FULL_IP` | `1`（开启）、`0`（关闭） | 关闭 | 控制日志是否记录完整的连接 IP。仅值为 `1` 时开启，其他值均不写入 IP。 |
| `DS3_STEAM_API_KEY` | 有效的 Steam Web API Key | 不查询游戏时长 | 查询联机玩家公开可访问的 Dark Souls III 游戏时长。 |

以上变量没有必须填写的项目。修改变量后，请彻底退出并重新启动 DS3ConnectionInfo；无需修改源码或重新编译。

## 2. 各项目详细说明

### DS3_CONNECTION_LOG：联机日志

- `1`：开启日志。
- `0`：不生成、不更新联机日志文件，不删除已有日志。
- 未设置、空值或其他值：默认开启。

默认日志路径为软件启动器所在目录下的 `connection_log\yy.MM\MM.dd.txt`，例如 `connection_log\26.12\12.21.txt`。直接运行主程序时，以主程序所在目录为准。目录不可写时，回退到 `%LOCALAPPDATA%\DS3ConnectionInfo\connection_log\yy.MM\MM.dd.txt`。

关闭日志不影响软件主窗口、悬浮层等功能，也不单独关闭 Steam 查询。

### DS3_LOG_FULL_IP：日志中的 IP 记录

- `1`：记录观察到的完整连接 IP 及对应地区。
- `0`、未设置、空值或其他值：只记录去重后的地区，不写入 IP。
- 若 `DS3_CONNECTION_LOG=0`，则不写联机日志，此项不会产生新日志。

默认地区记录示例（示意数据）：

```text
出现过的地区：中国 北京、中国 上海
```

开启 IP 记录后示例（使用文档示例 IP）：

```text
出现过的IP及地区：
  192.0.2.10（中国 北京）
```

该变量只控制日志内容，不改变地区查询或软件已有的网络信息显示。地区根据网络出口估算，Steam 中继地址不一定是玩家的实际网络地址。地区不可用时标记为未知。

关闭 IP 记录后，已有日志中曾经保存的 IP 不会自动删除。完整 IP 属于敏感连接信息，请仅用于本地网络排障，不公开传播。

### DS3_STEAM_API_KEY：魂3游戏时长查询

- 设置为自己的有效 Steam Web API Key：通过 Steam Web API 查询公开可访问的 Dark Souls III（App ID：374320）累计游戏时长，以小时为单位显示。
- 未设置或仅含空白：不发起该 Web API 查询。界面显示占位符，日志记录为“未知”。
- 若目标账号游戏详情不可见、接口请求失败或 Key 无效，可能无法获取时长。
- 若希望在主窗口或悬浮层中查看时长，需要在相应字段列表中启用“魂3游戏时长”。

可前往 [Steam Web API Key 页面](https://steamcommunity.com/dev/apikey) 获取自己的 Key（以该页面的申请条件为准）。

**家庭共享识别不依赖此 Key。** 软件通过 Steamworks 的认证回调判断共享状态及许可证所属 Steam 账号，因此不配置 Key 仍可使用家庭共享识别功能；没有获得成功认证结果时，状态可能为未知。

API Key 不应公开、提交到 Git、放进共享脚本或发送给其他人。软件不会将 Key 写入联机日志。

## 3. Windows 配置方法

### 方法 A：通过图形界面永久配置（推荐）

1. 在 Windows 搜索栏搜索“编辑帐户的环境变量”并打开；也可以按 `Win + R`，输入 `sysdm.cpl`，选择“高级” → “环境变量”。
2. 在上方的“用户变量”中选择“新建”，填写变量名与变量值。如已存在同名变量，选择“编辑”。
3. 点击确定。关闭并重新启动 DS3ConnectionInfo。若从之前已经打开的命令行或 IDE 启动，请先关闭并重开它；必要时注销后重新登录 Windows。
4. 恢复默认设置时，可以删除相应的用户变量。如果系统变量中也设置了同名项，应一并检查。

不必设置系统级环境变量，也不必在每次启动软件前重新配置。

### 方法 B：通过 PowerShell 永久配置

以下命令修改当前 Windows 用户的环境变量。按需要选用，不必全部执行。

```powershell
# 开启联机日志
[Environment]::SetEnvironmentVariable('DS3_CONNECTION_LOG', '1', 'User')

# 关闭联机日志
[Environment]::SetEnvironmentVariable('DS3_CONNECTION_LOG', '0', 'User')

# 开启完整 IP 记录（按需开启）
[Environment]::SetEnvironmentVariable('DS3_LOG_FULL_IP', '1', 'User')

# 关闭完整 IP 记录
[Environment]::SetEnvironmentVariable('DS3_LOG_FULL_IP', '0', 'User')
```

设置 Steam Web API Key（以下命令运行后再输入自己的 Key）：

```powershell
$key = Read-Host '请输入 Steam Web API Key'
[Environment]::SetEnvironmentVariable('DS3_STEAM_API_KEY', $key, 'User')
Remove-Variable key
```

完成后，关闭软件及旧的终端窗口，再重新打开软件，以便新进程取得更新后的环境变量。

### 恢复默认配置

在 PowerShell 中运行：

```powershell
[Environment]::SetEnvironmentVariable('DS3_CONNECTION_LOG', $null, 'User')
[Environment]::SetEnvironmentVariable('DS3_LOG_FULL_IP', $null, 'User')
[Environment]::SetEnvironmentVariable('DS3_STEAM_API_KEY', $null, 'User')
```

重新启动软件后（假定没有同名系统变量），日志默认开启，只记录地区，不主动通过 Web API 查询游戏时长。此前保存的日志不受影响。

## 4. 其他说明

- 上述三项是程序实际读取的专用运行时环境变量。Windows 的 `LOCALAPPDATA`、`ProgramFiles`、`WINDIR` 等为系统路径或构建环境，并非本软件额外提供的功能开关。
- 日志根目录不是环境变量。主程序支持 `--log-root=<绝对路径>` 启动参数；单文件启动器会自动传入其所在目录作为最后一个同名参数，因此通过单文件启动器通常无法用此参数覆盖日志目录。
- 详细日志结构与已知限制见 [联机日志说明](connection-log.md)。

对应源码：[ConnectionLog.cs](../DS3ConnectionInfo/ConnectionLog.cs)、[Player.cs](../DS3ConnectionInfo/Player.cs)、[SingleFileLauncher.cs](../packaging/SingleFileLauncher.cs)。
