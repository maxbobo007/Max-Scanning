using System.Globalization;

namespace MaxScanning.Settings;

/// <summary>Bilingual UI strings. Keys are the English text; Chinese is looked up when the UI language is zh.</summary>
public static class L
{
    public static bool Zh =>
        Config.Current.Language == "zh" ||
        (string.IsNullOrEmpty(Config.Current.Language) && CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh");

    public static string T(string en) => Zh && Map.TryGetValue(en, out var zh) ? zh : en;

    static readonly Dictionary<string, string> Map = new()
    {
        ["File"] = "文件", ["Edit"] = "编辑", ["View"] = "视图", ["Options"] = "选项", ["Window"] = "窗口", ["Help"] = "帮助",
        ["New scan..."] = "新建扫描...", ["New scan"] = "新建扫描", ["Open snapshot..."] = "打开快照...", ["Save snapshot..."] = "保存快照...",
        ["Export..."] = "导出...", ["Exit"] = "退出", ["Copy path"] = "复制路径", ["Copy name"] = "复制名称",
        ["Tag"] = "标签", ["Red"] = "红色", ["Green"] = "绿色", ["Blue"] = "蓝色", ["Yellow"] = "黄色", ["Clear tag"] = "清除标签", ["Clear all tags"] = "清除全部标签",
        ["Delete (Recycle Bin)"] = "删除（回收站）", ["Delete permanently"] = "永久删除", ["Back"] = "后退", ["Up one level"] = "转到上一层", ["Go to root"] = "转到根目录",
        ["Less detail"] = "精简信息", ["More detail"] = "更多信息", ["Show free space"] = "显示空闲空间", ["Show unknown space"] = "显示未知空间",
        ["Rescan"] = "重新扫描", ["Rescan this folder"] = "重新扫描此文件夹", ["Start watching"] = "开始监听", ["Stop watching"] = "停止监听", ["Event log console"] = "日志控制台",
        ["Configuration..."] = "配置...", ["Language"] = "语言", ["Restart as administrator (MFT turbo scan)"] = "以管理员身份重启（MFT 极速扫描）",
        ["New window on this view"] = "以当前视图新建窗口", ["Close window"] = "关闭窗口", ["Quick help"] = "快速帮助", ["Filter help"] = "过滤器帮助", ["About"] = "关于",
        ["Pause"] = "暂停", ["Resume"] = "继续", ["Stop"] = "停止", ["Filter"] = "过滤器", ["Apply"] = "应用", ["Clear"] = "清除",
        ["Open"] = "打开", ["Open in Explorer"] = "在资源管理器中显示", ["Open command prompt here"] = "在此处打开命令提示符", ["Properties"] = "属性", ["Zoom in"] = "放大进入",
        ["Choose a drive or enter a path"] = "选择一个驱动器或输入一个路径", ["Path:"] = "路径(&P):", ["Browse..."] = "浏览...", ["Start"] = "开始", ["Cancel"] = "取消", ["OK"] = "确定",
        ["Drive"] = "驱动器", ["Label"] = "卷标", ["File system"] = "文件系统", ["Total"] = "总容量", ["Free"] = "可用", ["Used"] = "已用",
        ["Scanning"] = "正在扫描", ["Ready"] = "就绪", ["files"] = "个文件", ["folders"] = "个文件夹", ["Size"] = "大小", ["Size on disk"] = "占用空间",
        ["Modified"] = "修改时间", ["Created"] = "创建时间", ["Accessed"] = "访问时间", ["Attributes"] = "属性", ["Path"] = "路径", ["of parent"] = "占上级",
        ["Free space"] = "可用空间", ["Unknown space"] = "未知空间", ["small items"] = "个小项目", ["Scan finished"] = "扫描完成", ["Scan cancelled"] = "扫描已取消",
        ["Graphics"] = "图形", ["Effects"] = "效果", ["Actions"] = "动作", ["Colors"] = "颜色",
        ["Minimum cell size (px)"] = "最小单元尺寸(像素)", ["Aspect ratio (left = tall, right = wide)"] = "比例（左=高，右=宽）", ["Initial detail level"] = "初始详细级别", ["Font size"] = "字体大小",
        ["Sort items by size"] = "按大小排序项目(&S)", ["Cushion shading"] = "立体阴影", ["Use size on disk instead of size"] = "使用占用空间代替文件大小",
        ["Refresh delay (ms, low = smooth)"] = "刷新延迟（毫秒，低=平滑）", ["Zoom time (ms)"] = "缩放时间（毫秒）", ["Dynamic zoom (relayout while zooming)"] = "使用动态缩放（缩放时实时调整内容）",
        ["Scan alternate data streams (slow)"] = "交替数据流扫描（慢）", ["Pop up event log console on new events"] = "新事件出现时弹出日志控制台", ["Log scan warnings"] = "日志记录扫描警告",
        ["Debug log"] = "调试日志", ["Flash window when scan completes"] = "扫描完成后闪动窗口", ["Keep tooltip when mouse moves between items"] = "鼠标在项目间移动时保持提示框",
        ["Use NTFS MFT turbo scan when possible"] = "尽可能使用 NTFS MFT 极速扫描", ["Confirm before delete"] = "删除前确认", ["Scan threads"] = "扫描线程数",
        ["Level contrast"] = "水平对比", ["Border contrast"] = "边界对比", ["Highlight on hover"] = "鼠标悬停高亮", ["Fade on mouse leave"] = "鼠标离开变淡", ["Highlight levels"] = "高亮层数",
        ["Folder"] = "文件夹", ["Stream"] = "数据流", ["Import..."] = "导入...", ["Export config..."] = "导出配置...", ["Defaults"] = "恢复默认",
        ["Export current view"] = "导出当前显示的内容", ["Preset"] = "预设", ["Header"] = "头部内容", ["Detail (one line per item)"] = "详细（每项一行）", ["Footer"] = "尾部内容",
        ["Sort"] = "排序", ["Max depth (0 = all)"] = "最大深度（0=全部）", ["Include files"] = "包含文件", ["Include folders"] = "包含文件夹", ["Minimum size"] = "最小大小",
        ["Preview (may show partial data)"] = "预览（可能只显示部分数据）", ["Save preset"] = "保存配置", ["Delete preset"] = "删除配置", ["Export to file..."] = "导出为文件...",
        ["Import presets..."] = "从文件中导入配置...", ["Export presets..."] = "导出配置到文件中...", ["Placeholders"] = "占位符", ["Escaping"] = "转义",
        ["Copy log"] = "复制日志", ["Clear log"] = "清空日志", ["Save log..."] = "保存日志...", ["Warning"] = "警告", ["Info"] = "信息",
        ["Watching for changes"] = "正在监听变化", ["Not elevated: using parallel scan. Restart as administrator for MFT turbo scan."] = "未以管理员运行：使用多线程扫描。以管理员身份重启可启用 MFT 极速扫描。",
        ["Delete"] = "删除", ["Are you sure you want to delete"] = "确定要删除", ["items"] = "项", ["Snapshot"] = "快照", ["Method"] = "方式", ["Elapsed"] = "耗时",
        ["Filter error"] = "过滤器错误", ["Nothing to show with the current filter"] = "当前过滤器下没有可显示的内容", ["Select a drive or folder to scan"] = "选择要扫描的驱动器或文件夹",
        ["Recent"] = "最近", ["Scan"] = "扫描", ["Volume"] = "卷", ["Memory"] = "内存", ["Hidden"] = "隐藏", ["System"] = "系统", ["Hard links"] = "硬链接",
        ["Size metric"] = "大小口径", ["Logical size"] = "文件大小", ["Allocated size"] = "占用空间", ["Breadcrumb"] = "路径", ["Escape"] = "转义",
        ["Unsorted"] = "不排序", ["Size (desc)"] = "大小（降序）", ["Size (asc)"] = "大小（升序）", ["Name (A-Z)"] = "名称（A-Z）", ["Name (Z-A)"] = "名称（Z-A）", ["Newest first"] = "最新优先",
        ["Preset name"] = "配置名称", ["Built-in presets cannot be deleted"] = "内置配置无法删除", ["Exported"] = "已导出", ["lines"] = "行",
        ["Access denied"] = "拒绝访问", ["Reparse point"] = "重解析点", ["Error"] = "错误", ["Done"] = "完成", ["Merging"] = "合并", ["Reading MFT"] = "读取 MFT",
        ["Enumerating"] = "枚举目录", ["Copy to clipboard"] = "复制到剪贴板", ["Building tree"] = "构建目录树", ["Rescan needed"] = "需要重新扫描", ["Tagged"] = "已标记",
        // installed programs / uninstall
        ["Installed programs"] = "已安装程序", ["Installed programs..."] = "已安装程序...", ["Programs"] = "程序", ["Name"] = "名称", ["Publisher"] = "发布者",
        ["Installed"] = "安装日期", ["Version"] = "版本", ["Location"] = "位置", ["Uninstall"] = "卸载", ["Open location"] = "打开所在位置",
        ["Show in treemap"] = "在树图中查看", ["Refresh"] = "刷新", ["Search name, publisher or folder"] = "搜索名称、发布者或文件夹",
        ["Reading installed programs..."] = "正在读取已安装程序...", ["shared"] = "共用", ["{0} programs · {1}"] = "{0} 个程序 · {1}", ["{0} shown"] = "显示 {0} 个",
        ["Install folder unknown"] = "安装目录未知", ["High"] = "可靠", ["Medium"] = "较可靠", ["Low"] = "推测",
        ["InstallLocation"] = "注册表安装位置", ["DisplayIcon"] = "程序图标路径", ["UninstallString"] = "卸载程序路径", ["NameMatch"] = "按名称匹配",
        ["Copy uninstall command"] = "复制卸载命令", ["Copy registry key"] = "复制注册表项", ["Uninstall {0}?"] = "确定卸载 {0}？", ["Command"] = "命令",
        ["waiting for {0} uninstaller..."] = "正在等待 {0} 的卸载程序...", ["Uninstall {0}: {1}"] = "卸载 {0}：{1}", ["Uninstall cancelled"] = "已取消卸载",
        ["Could not start uninstaller"] = "无法启动卸载程序", ["{0} is still installed (exit code {1})"] = "{0} 仍未卸载（退出码 {1}）",
        ["{0} removed in {1:F0} s"] = "{0} 已卸载，用时 {1:F0} 秒", ["Leftovers"] = "残留",
        ["{0} was removed, but its folder is still there:\n\n{1}\n\nShow the leftovers in the treemap?"] = "{0} 已卸载，但安装目录仍在：\n\n{1}\n\n在树图中查看残留文件？",
        ["Uninstall {0}..."] = "卸载 {0}...", ["Stop waiting"] = "停止等待",
        // leftovers / quarantine
        ["Quarantine"] = "隔离区", ["Quarantine..."] = "隔离区...", ["Force remove..."] = "强制删除...",
        ["The uninstaller of {0} is missing:\n{1}\n\nForce remove it? Max Scanning removes its folder, shortcuts and registry entries instead (undoable)."] = "{0} 的卸载程序不见了：\n{1}\n\n要强制删除吗？Max Scanning 会改为删除它的文件夹、快捷方式和注册表项（可撤销）。",
        ["Force remove {0}?\n\nIts uninstaller will not run. Max Scanning removes the program's folder, shortcuts and registry entries, and keeps them in quarantine so you can undo it."] = "强制删除 {0}？\n\n不会运行它的卸载程序。Max Scanning 直接删除它的文件夹、快捷方式和注册表项，并放进隔离区，随时可以撤销。",
        ["Item"] = "项目", ["Type"] = "类型", ["Why"] = "原因", ["Files and folders"] = "文件和文件夹", ["Registry"] = "注册表",
        ["Remove (undoable)"] = "删除（可撤销）", ["Remove selected (undoable)"] = "删除所选（可撤销）", ["Select all"] = "全选", ["Select none"] = "全不选", ["Close"] = "关闭",
        ["Looking for what {0} left behind..."] = "正在查找 {0} 留下的残留...", ["{0} left nothing behind."] = "{0} 没有留下残留。",
        ["{0} items found. Checked items look safe to remove; grey ones are less certain."] = "找到 {0} 项。勾选的可以放心删除；灰色的把握较小，默认不勾选。",
        ["Folder"] = "文件夹", ["File"] = "文件", ["Registry key"] = "注册表项", ["Registry value"] = "注册表值", ["{0} selected · {1}"] = "已选 {0} 项 · {1}",
        ["Remove {0} items ({1})?\n\nThey are moved to the quarantine and can be restored from File › Quarantine for 30 days."] = "删除 {0} 项（{1}）？\n\n它们会移到隔离区，30 天内可以在“文件 › 隔离区”恢复。",
        ["{0} items can only be removed by an administrator (Program Files, ProgramData, machine-wide registry).\n\nContinue as administrator?"] = "有 {0} 项需要管理员权限才能删除（Program Files、ProgramData、系统级注册表）。\n\n以管理员身份继续？",
        ["Removed {0} items ({1}). Undo any time from File › Quarantine."] = "已删除 {0} 项（{1}）。可随时在“文件 › 隔离区”撤销。",
        ["Items on other drives went to the Recycle Bin."] = "其他磁盘上的项目已移到回收站。",
        ["{0} items could not be removed (in use or access denied). Close the program or restart Windows, then try again:"] = "有 {0} 项没能删除（正在使用或没有权限）。关闭相关程序或重启 Windows 后再试：",
        ["Install folder"] = "安装目录", ["Name match in Roaming"] = "Roaming 中名称匹配", ["Name match in Local"] = "Local 中名称匹配", ["Name match in LocalLow"] = "LocalLow 中名称匹配",
        ["Name match in ProgramData"] = "ProgramData 中名称匹配", ["Name match under publisher folder"] = "发布者文件夹下名称匹配", ["Store app data"] = "应用商店应用数据",
        ["Shortcut into install folder"] = "指向安装目录的快捷方式", ["Shortcut to a missing file"] = "目标已不存在的快捷方式", ["Start menu folder"] = "开始菜单文件夹",
        ["Name match"] = "名称匹配", ["Name match under publisher key"] = "发布者项下名称匹配", ["Startup entry into install folder"] = "指向安装目录的开机启动项",
        ["Startup entry to a missing file"] = "目标已不存在的开机启动项", ["App path into install folder"] = "指向安装目录的 App Paths", ["COM class from install folder"] = "来自安装目录的 COM 组件",
        ["Uninstall entry"] = "卸载登记项", ["Removed"] = "删除时间", ["Program"] = "程序", ["Items"] = "项数", ["Status"] = "状态", ["Error"] = "错误",
        ["Restore"] = "恢复", ["Open folder"] = "打开文件夹", ["Removed items are kept here for 30 days, then deleted automatically."] = "删除的项目在这里保留 30 天，之后自动清除。",
        ["{0} items still need an administrator"] = "还有 {0} 项需要管理员权限", ["Can be restored"] = "可以恢复", ["In the Recycle Bin"] = "在回收站中", ["Nothing left to restore"] = "没有可恢复的项目",
        ["Pending"] = "待处理", ["Quarantined"] = "已隔离", ["Recycled"] = "已进回收站", ["Missing"] = "已不存在", ["Denied"] = "需要管理员", ["Failed"] = "失败", ["Restored"] = "已恢复",
        ["Put back {0} items removed from {1}?"] = "恢复从 {1} 删除的 {0} 项？", ["Some items can only be put back by an administrator. Continue as administrator?"] = "部分项目需要管理员权限才能恢复。以管理员身份继续？",
        ["Restored items of {0}"] = "已恢复 {0} 的项目", ["not restored"] = "项未恢复", ["Items that went to the Recycle Bin have to be restored from the Recycle Bin."] = "进了回收站的项目需要在回收站里还原。",
        ["Delete the quarantined items of {0} permanently? This cannot be undone."] = "永久删除 {0} 的隔离项目？此操作无法撤销。",
        ["Some files can only be deleted by an administrator. Continue as administrator?"] = "部分文件需要管理员权限才能删除。以管理员身份继续？",
        ["MsiComponents"] = "Windows Installer 组件", ["SteamManifest"] = "Steam 清单", ["StorePackage"] = "应用商店包",
    };
}
