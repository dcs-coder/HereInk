import AppKit

final class MacUpdater: NSObject {
    static let shared = MacUpdater()
    var canPrompt: () -> Bool = { true }
    private let defaults = UserDefaults.standard
    private let enabledKey = "automaticUpdateChecks"
    private let timeKey = "lastUpdateCheck"
    private let current = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "2.6.0"
    private let releases = "https://github.com/dcs-coder/HereInk/releases"
    private weak var entry: NSMenuItem?
    private var busy = false
    private var timer: Timer?
    private var pending: String?
    private var notified = false

    func addMenuItems(to menu: NSMenu) {
        defaults.register(defaults: [enabledKey: true])
        let item = menu.addItem(withTitle: "检查更新…", action: #selector(checkNow), keyEquivalent: "")
        item.target = self; entry = item
        let auto = menu.addItem(withTitle: "自动检查更新", action: #selector(toggle(_:)), keyEquivalent: "")
        auto.target = self
        auto.state = defaults.bool(forKey: enabledKey) ? .on : .off
    }
    func start() {
        defaults.register(defaults: [enabledKey: true])
        timer?.invalidate()
        timer = Timer.scheduledTimer(withTimeInterval: 60, repeats: true) { [weak self] _ in self?.background() }
        DispatchQueue.main.asyncAfter(deadline: .now() + 15) { [weak self] in self?.background() }
    }
    @objc private func toggle(_ sender: NSMenuItem) {
        let enabled = !defaults.bool(forKey: enabledKey)
        defaults.set(enabled, forKey: enabledKey)
        sender.state = enabled ? .on : .off
        if enabled { background() }
    }
    private func background() {
        guard defaults.bool(forKey: enabledKey), canPrompt(), !busy else { return }
        if let tag = pending, !notified {
            notified = true
            prompt(tag)
            return
        }
        let elapsed = Date().timeIntervalSince1970 - defaults.double(forKey: timeKey)
        if elapsed >= 86400 || elapsed < 0 { check(manual: false) }
    }
    @objc private func checkNow() {
        if let tag = pending { notified = true; prompt(tag) }
        else { check(manual: true) }
    }
    static func version(_ text: String) -> [Int]? {
        let parts = text.split(separator: ".", omittingEmptySubsequences: false)
        guard parts.count == 3 else { return nil }
        var result = [Int]()
        for part in parts {
            guard part.count <= 5, let v = Int(part), (0...65534).contains(v), String(v) == String(part) else { return nil }
            result.append(v)
        }
        return result
    }
    private struct Release: Decodable { let draft: Bool; let prerelease: Bool; let tag_name: String }
    private func check(manual: Bool) {
        guard !busy else { return }
        busy = true
        if manual { entry?.title = "正在检查更新…" }
        defaults.set(Date().timeIntervalSince1970, forKey: timeKey)
        let url = URL(string: "https://api.github.com/repos/dcs-coder/HereInk/releases/latest")!
        var request = URLRequest(url: url, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 15)
        request.setValue("HereInk-Update", forHTTPHeaderField: "User-Agent")
        let session = URLSession(configuration: .ephemeral)
        session.dataTask(with: request) { [weak self] data, response, _ in
            var tag: String?
            if let http = response as? HTTPURLResponse, http.statusCode == 200, http.url == url,
               let data = data, data.count < 262144, let r = try? JSONDecoder().decode(Release.self, from: data),
               !r.draft, !r.prerelease, r.tag_name.first == "v",
               MacUpdater.version(String(r.tag_name.dropFirst())) != nil { tag = r.tag_name }
            let result = tag
            DispatchQueue.main.async { self?.finish(result, manual: manual) }
        }.resume()
        session.finishTasksAndInvalidate()
    }
    private func finish(_ tag: String?, manual: Bool) {
        busy = false
        entry?.title = "检查更新…"
        if !manual && !defaults.bool(forKey: enabledKey) { return }
        guard let tag = tag, let found = Self.version(String(tag.dropFirst())), let local = Self.version(current) else {
            if manual && canPrompt() { show("暂时无法检查更新", "请检查网络或稍后再试。") }
            return
        }
        if local.lexicographicallyPrecedes(found) {
            pending = tag; notified = false
            entry?.title = "发现新版 \(tag)，查看更新…"
            if canPrompt() { notified = true; prompt(tag) }
        } else {
            pending = nil
            if manual && canPrompt() { show("已是最新版本", "当前版本为 \(current)。") }
        }
    }
    private func show(_ title: String, _ message: String) {
        let alert = NSAlert()
        alert.messageText = title
        alert.informativeText = message
        alert.addButton(withTitle: "关闭")
        alert.addButton(withTitle: "查看发布页")
        if alert.runModal() == .alertSecondButtonReturn { NSWorkspace.shared.open(URL(string: releases + "/latest")!) }
    }
    private func prompt(_ tag: String) {
        guard canPrompt() else { return }
        let alert = NSAlert()
        alert.messageText = "圈这里有新版本 \(tag)"
        alert.informativeText = "当前版本为 \(current)。打开 GitHub 发布页可查看说明并下载 macOS 版。请退出旧版后再替换应用，原有偏好会保留。"
        alert.addButton(withTitle: "稍后")
        alert.addButton(withTitle: "查看并下载更新")
        if alert.runModal() == .alertSecondButtonReturn { NSWorkspace.shared.open(URL(string: releases + "/tag/" + tag)!) }
    }
}
