# 联机日志与可选 Steam 查询

开发分支：feature/connection-log-steam-api。尚未进行 Windows 编译和实际联机验证。

## 配置

- DS3_CONNECTION_LOG：默认启用；设置为 0 可关闭。
- DS3_LOG_FULL_IP：默认不保存完整地址；仅在明确需要且有适当权限的本地诊断环境中设为 1。
- DS3_STEAM_API_KEY：未配置时不调用 Steam Web API；配置后查询家庭共享状态及 DS3（374320）累计时长。密钥不要提交到仓库。

环境变量由进程启动时继承，修改后重新启动程序。日志不会包含密钥、请求 URL 或共享出借者的 Steam ID。

## 文件位置和格式

优先保存于外层启动器所在目录的 connection_log/yy.MM/MM.dd.txt，不能写入时回退至 %LOCALAPPDATA%/DS3ConnectionInfo/connection_log/yy.MM/MM.dd.txt。直接运行主程序时采用主程序目录。UTF-8，无 BOM，每行一条 JSON 记录。

事件类型：player_observed、player_update、player_sample、endpoint_observed、player_departed、steam_api_result。稳定字段变化时记录，血量与网络指标另每 30 秒采样。异步查询结果可在玩家离开后追加。日期以本地时间为准。

## 限制

P2P 数据来自现有 GetCoplayFriend / GetP2PSessionState 轮询（约 500 ms），无法保证捕获两次采样之间结束的尝试，亦无法保证获取 Steam 中继背后的真实 IP。游戏内编号目前为槽位，并非独立的角色实体 ID。日志中的状态和数据是本地可观测信息，不代表对方存档或账号所有权的确证。日志含玩家信息，请勿公开传播，按需删除。

## 本地验证

1. 无 API Key 启动，确认原有功能正常，并在联机后生成日志。
2. 配置有效 Key，确认新增两列和 steam_api_result；私密游戏库应显示未知。
3. 短时间连接、离开、再次连接，检查事件；检查无重复的高频稳定字段写入。
4. 在不可写目录启动，确认回退目录；检查 DS3_CONNECTION_LOG=0 时不写日志。
5. 运行 BUILDING.md 中的构建和回归检查。现有测试若硬编码 20 列，需按新增 22 列检查。
