# Configuration

Which settings the packages read from `IConfiguration` (appsettings, environment variables, any configuration
provider), under which keys, with what defaults. **Most packages read no configuration at all** — their options are
set in code, at the call that adds them — so this page is short on purpose. The HTTP surface those settings shape
is in [http-api.md](http-api.md).

## Packages that read configuration

### `Chat` — `Iyu.Server.Chat`

| Key | Type | Default | |
|---|---|---|---|
| `Chat:Enabled` | bool | `false` | `AddIyuChat` and `UseIyuChat` do nothing unless it is `true`. It is read from configuration only — there is no code switch |
| `Chat:*` (every other key) | — | — | Bound onto the chat server's own options; their keys are that package's, not this one's |

See [Chat](../README.md#chat-iyuserverchat).

### `VaultAI` — `Iyu.VaultAI`

Bound once onto `VaultAISettings` by whichever of `AddVaultAIReports`, `AddVaultAIEmbed` or
`AddVaultAIFolderChatbots` is called first. There is no code overload: these keys are the way to set it.
`VaultAI:Url` doubles as the switch — while it is empty, the reports, the embed routes and the chatbots stay off.

| Key | Type | Default | |
|---|---|---|---|
| `Url` | string | empty | The chat service's address; empty turns the package off |
| `Token` | string | empty | The service token |
| `AllowUntrustedServerCertificate` | bool | `false` | |
| `AuthorizationPolicy` | string | none — any signed-in user | Guards the report API, the viewer and the embed routes |
| `AllowAnonymous` | bool | `false` | Lifts that guard |
| `ReportEditPolicy` | string | none — `AuthorizationPolicy` alone | A second policy that editing a report and deleting an output must also satisfy. Must be registered; cannot be combined with `AllowAnonymous` |
| `ScheduleReports` | bool | `true` | Set `false` on all but one server sharing a report folder |
| `ReportAgentId` | Guid | empty | |
| `ReportPath` | string | `reports` | |
| `BasePath` | string | `/vault-ai-reports` | Where the report viewer is served |
| `Title` | string | `Vault AI 리포트` | The viewer's title |
| `DataSourceNote` | string | none | Shown in a report's closing note |
| `RequestTimeout` | TimeSpan | `00:10:00` | Must be greater than zero — checked at startup |
| `ChannelId` | string | none | |
| `EmbedChannels` | list of `{ Id, Label }` | empty | Checked when the embed routes are mapped |
| `EmbedOrigin` | string | `Url` | |
| `EmbedTokenTimeout` | TimeSpan | `00:00:10` | |

`VaultAI:Chatbots` binds onto `VaultAIFolderChatbotOptions`, validated at startup. `Enabled` is read from
configuration only.

| Key | Type | Default | |
|---|---|---|---|
| `Enabled` | bool | `false` | Nothing is registered unless it is `true` |
| `Path` | string | empty | The folder whose subfolders become chatbots |
| `Prefix` | string | `chatbot:` | |
| `RescanMinutes` | int | `10` | |
| `DeleteGraceHours` | int | `24` | |
| `MaxFileMB` | int | `200` | A larger file is skipped, not uploaded; zero or less: no limit |
| `AdoptForeign` | bool | `false` | |
| `McpAllowedHosts` | list of string | none — any host | |
| `ManifestPath` | string | `App_Data/vault-ai-chatbots.manifest.json` | |
| `Models:Index`, `Models:Answer`, `Models:Embedding`, `Models:Rerank` | string (a model id) | empty | |
| `Models:MinLanguageContextLength` | int | `65536` | |

See [Scheduled reports](../README.md#scheduled-reports-iyuvaultai) and
[Folder chatbots](../README.md#folder-chatbots-iyuvaultai).

### `DOTNET_RUNNING_IN_CONTAINER` — `Iyu.MainServer`

Read as a configuration key, falling back to the environment variable of the same name. When it is `true` and
the cookie key ring is the container's local one, startup refuses; `IdentityTokenOptions.AllowContainerLocalKeyRing`
accepts it in code. See [Identity](../README.md#identity).

## Packages whose options are set in code

These read no configuration key. Their options are set at the call that adds the package — see that package's
README section. Those marked † are registered as `IOptions<T>`, so a host that wants them in configuration can
bind a section onto them itself (`services.AddOptions<T>().Bind(section)`); the package never does.

| Package | Options |
|---|---|
| `Iyu.AI` | `IyuAIOptions` † |
| `Iyu.AI.IronHive` | `IronHiveModelOptions` †, `IronHiveGuardOptions`, `IronHiveEndpointOptions` |
| `Iyu.AI.Conversations` | `ConversationsOptions` †, `FollowUpOptions` †, `ChatEngineOptions`, `ModelEngineSelectorOptions` † |
| `Iyu.AI.Conversations.DataQuery` | `DataQueryEngineOptions` |
| `Iyu.AI.Conversations.DocumentQuery` | `DocumentQueryEngineOptions` |
| `Iyu.BulkImport` | `IyuBulkImportOptions` † |
| `Iyu.Data` | `IyuChangeFeedOptions` |
| `Iyu.DataQuery` | `DataQueryOptions` † |
| `Iyu.DataQuery.PostgreSql` | `PostgreSqlDataQueryOptions`, `PostgreSqlGuardOptions` |
| `Iyu.DataQuery.SqlServer` | `SqlServerDataQueryOptions`, `SqlServerGuardOptions` |
| `Iyu.DocConvert` | `GotenbergOptions` |
| `Iyu.DocumentQuery` | `DocumentQueryOptions` †, `DocumentChunkingOptions` |
| `Iyu.DocumentQuery.FluxIndex` | `FluxIndexDocumentQueryOptions` |
| `Iyu.FileServer` | `FileGatewayOptions`, `FileSystemOptions` |
| `Iyu.FileServer.Azure` | `AzureBlobOptions` |
| `Iyu.Lowline` | `IyuLowlineOptions` †, `IyuLowlineSettlerOptions` |
| `Iyu.MainServer` | `IyuMainServerOptions`, `IdentityTokenOptions` |
| `Iyu.MainServer.OpenIdConnect` | `BackChannelLogoutOptions` |
| `Iyu.Notifications` | `IyuNotificationsOptions` † |
| `Iyu.UBoard` | `IyuUBoardOptions` † — its switches are set only through `Boards()`, `Screen()` and `Catalog()` |
