# Changelog

本页记录项目中值得关注的变更。格式遵循 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)。发布日按北京时间（UTC+8）计算，点击版本号可查看发布说明。

## [Unreleased]

### Changed

- 开发版单独存放配置和 WebView2 缓存，可与正式版同时运行。
- 调整开发版窗口和任务栏图标的绘制方式。

## [2.2.6] - 2026-12-26

### Added

- 新增 CBZ 阅读页，支持左右翻页、上下滚动、缩放、跳页和查看单册元数据。
- EPUB 转换可按系列选择范围，逐册调整卷号、番外标记、标题和输出路径，并拖动分栏。

### Changed

- 作品匹配时过滤小说类条目。
- 番外的 `Number` 可手动编辑，切换格式时同步更新卷号和话号的编辑状态。

## [2.2.5] - 2026-12-23

### Changed

- 收藏状态和收集完整度只写入 `series.json`。
- 应用全部时按差异同步共有字段，跳过内容相同的 CBZ。

### Fixed

- 修复仅修改系列字段后，单册保存仍会误写当前 CBZ 的问题。

## [2.2.4] - 2026-12-22

### Added

- 新增「仅写入系列元数据」，将共有字段同步到各册，保留单册标题、卷号、ISBN、链接、简介和日期。
- 支持从链接下载封面并预览，也可从标题浮窗手动换图。

### Changed

- 封面先存入缓存，确认写入后再保存到系列目录。写入后只重扫受影响的系列。

### Fixed

- 修复重新扫描时其他链接混入当前条目的问题。

## [2.2.3] - 2026-12-21

### Added

- 支持通过 Bangumi 分卷链接抓取本册资料，先填入草稿并保留手填字段。
- 新增「仅刮削系列数据」选项，可跳过分卷抓取。

## [2.2.2] - 2026-12-16

### Added

- 普通系列和多卷合一模式均支持匹配分卷简介，日志记录各卷的配对结果。

### Changed

- `Summary` 优先使用分卷简介，缺失时沿用系列简介，保留手工编辑的内容。

## [2.2.1] - 2026-12-15

### Added

- 新增多卷合一模式，按系列记住选择，以 KMOE 为主并关联 Bangumi 的分卷标题、ISBN、链接和出版日期。
- 可锁定系列，自动刮削时跳过已锁定的书。
- 可拖动调整元数据来源的优先级。

## [2.2.0] - 2026-12-11

### Added

- 新增 MangaBaka、AniList、MyAnimeList 和 KMOE 四个来源，支持按外部数据库 ID 匹配。
- 支持按模板批量重命名文件和目录，执行前可预览新旧路径。
- 支持拖动分隔条调整各栏宽度。

### Changed

- 按书名搜索时统一由 Bangumi 提供候选条目。

## [2.1.2] - 2026-11-30

### Added

- 新增设置页和 `Ctrl+,` 快捷键，支持迁移旧配置。
- 支持 Bangumi OAuth 授权。

### Changed

- 调整日志查看入口和设置项分组。

## [2.1.1] - 2026-11-26

### Changed

- 单册写入后保留选中项，省去整库重扫。
- `Tab` 键在当前编辑区域内循环切换焦点。

## [2.1.0] - 2026-11-25

### Added

- 分开编辑系列和单册资料，可仅应用本册或应用全部。
- 在系列目录保存系列资料和收藏状态。
- 新增自动刮削和写入前备份 CBZ 的选项。

### Changed

- 元数据默认写入目标改为 Kavita Custom。

## [2.0.0] - 2026-11-23

### Added

- 新增漫画库扫描和元数据刮削，支持匹配 Bangumi、MangaUpdates 和 MangaDex 条目。
- 支持预览、写入和回退元数据，可更新 CBZ 内的 `ComicInfo.xml` 和系列目录中的资料。

### Changed

- ComicConverter 更名为 ComicManager，安装向导可识别旧版并迁移配置。

## [1.0.7] - 2026-11-02

### Added

- 转换和格式互转日志逐个列出成功文件和失败原因。

### Changed

- 提示窗口按内容调整宽度。

## [1.0.6] - 2026-11-01

### Changed

- 更换应用图标，提供适合不同显示缩放比例的多种尺寸。

## [1.0.5] - 2026-10-31

### Added

- 卸载后复查残留文件，显示未清理的路径并提供重试入口。
- 卸载向导支持从执行页返回上一步。

## [1.0.4] - 2026-10-31

### Changed

- 按「转换」和「输出」重新组织菜单，部分操作改为在当前页面确认。

## [1.0.3] - 2026-10-30

### Changed

- 主窗口标题和安装包文件名显示版本号。
- 安装和卸载向导增加程序占用提示及处理选项。

## [1.0.2] - 2026-10-30

### Added

- 卷名和话名支持简繁转换，可单独关闭以保留原题字形。

### Changed

- 调整菜单、关于窗口和界面强调色。

## [1.0.1] - 2026-10-30

### Added

- 以 ComicConverter 发布，按 EPUB 的阅读顺序提取图片并生成包含 `ComicInfo.xml` 的 CBZ。
- 支持转换预演、Kavita 和 Komga 双兼容输出，以及已有 CBZ 的重新打包。

[Unreleased]: https://github.com/RexLee0929/ComicManager/compare/v2.2.6...HEAD
[2.2.6]: https://github.com/RexLee0929/ComicManager/releases/tag/v2.2.6
[2.2.5]: https://github.com/RexLee0929/ComicManager/releases/tag/v2.2.5
[2.2.4]: https://github.com/RexLee0929/ComicManager/releases/tag/v2.2.4
[2.2.3]: https://github.com/RexLee0929/ComicManager/releases/tag/v2.2.3
[2.2.2]: https://github.com/RexLee0929/ComicManager/releases/tag/v2.2.2
[2.2.1]: https://github.com/RexLee0929/ComicManager/releases/tag/v2.2.1
[2.2.0]: https://github.com/RexLee0929/ComicManager/releases/tag/v2.2.0
[2.1.2]: https://github.com/RexLee0929/ComicManager/releases/tag/v2.1.2
[2.1.1]: https://github.com/RexLee0929/ComicManager/releases/tag/v2.1.1
[2.1.0]: https://github.com/RexLee0929/ComicManager/releases/tag/v2.1.0
[2.0.0]: https://github.com/RexLee0929/ComicManager/releases/tag/v2.0.0
[1.0.7]: https://github.com/RexLee0929/ComicManager/releases/tag/v1.0.7
[1.0.6]: https://github.com/RexLee0929/ComicManager/releases/tag/v1.0.6
[1.0.5]: https://github.com/RexLee0929/ComicManager/releases/tag/v1.0.5
[1.0.4]: https://github.com/RexLee0929/ComicManager/releases/tag/v1.0.4
[1.0.3]: https://github.com/RexLee0929/ComicManager/releases/tag/v1.0.3
[1.0.2]: https://github.com/RexLee0929/ComicManager/releases/tag/v1.0.2
[1.0.1]: https://github.com/RexLee0929/ComicManager/releases/tag/v1.0.1
