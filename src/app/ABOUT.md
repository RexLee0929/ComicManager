## **{NAME}** **{VERSION}**

{TAGLINE}

把漫画站点下载的 EPUB 批量整理成 Kavita / Komga 能正确识别的 CBZ 库，并为已有 CBZ 补齐元数据。转换在本机完成；刮削按需联网查询条目，只发送检索词与认证信息，不上传漫画文件。日志可能含路径与认证相关信息，分享前请检查脱敏。

**主要功能**

- EPUB → CBZ：按 spine 取真实页序，图片字节原样拷贝，不重编码、不掉画质
- 双服务器格式：Kavita（Volume 排序）/ Komga（Number 排序）/ 双兼容，可互转
- 元数据刮削：Bangumi 搜标题，七个来源按语言优先级补字段；可按条目 id 直取，查不到就手填；支持多卷合一与「刮削全部」，锁定的系列只跳过自动刮削；逐册简介写入单册，系列简介存入 series.json
- 写回方式：替换包内 ComicInfo.xml（图片不动，原文件可备份为 .bak）；系列目录必写 series.json（Kavita Custom 库按它读系列数据），封面可勾选下载
- 阅读方向：刮削时按来源资料推断，写进 ComicInfo 的 Manga 字段；转换页不判方向
- 繁转简：内置 OpenCC 词表，含假名的日文标题整条保留
- 预演：只读元数据不写文件，先看命名与 XML 结果再动手

**快捷键**

Ctrl+O 添加源目录　Ctrl+Shift+O 更换输出目录　Ctrl+E 打开输出目录
Ctrl+L 清空日志　Ctrl+Shift+L 清空预演结果　Ctrl+S 仅应用本册（刮削页）
Ctrl+, 打开设置　F5 刷新界面　Alt+F4 退出

{NAME} 是免费软件，依据 MIT License 分发。
© 2026 {AUTHOR}　保留所有权利。
