using System.Net;
using System.Net.Http;
using ZZZ.Models;
using ZZZ.Services;
using ZZZ.Configuration;
using ZZZ.ViewModels;
using System.Windows.Input;

var failures = new List<string>();
var passed = 0;

Check(!SiteClassifier.IsThirdParty("https://www.example.com/page", "https://static.example.com/app.js"), "same registrable domain");
Check(SiteClassifier.IsThirdParty("https://alice.github.io/", "https://bob.github.io/"), "private PSL github.io tenants");
Check(SiteClassifier.IsThirdParty("https://alice.appspot.com/", "https://bob.appspot.com/"), "private PSL appspot.com tenants");
Check(SiteClassifier.IsThirdParty("https://alice.co.za/", "https://bob.co.za/"), "multi-label ICANN suffix");
Check(SiteClassifier.IsThirdParty("http://example.com/", "https://example.com/"), "schemeful site boundary");

var sessionSnapshot = SessionService.BuildSnapshot(new (string Url, bool IsPrivate)[]
{
    ("https://public.example/", false),
    ("https://private.example/", true),
    ("https://public.example/", false),
    (BrowserHome.StartPageUrl, false),
    ("not a URL", false)
});
Check(sessionSnapshot.SequenceEqual(new[] { "https://public.example/", "https://public.example/" }), "session snapshots exclude private tabs, invalid URLs, and the start page while preserving tab order and duplicates");
await CheckSessionJournalAsync();
await CheckProtectedBrowserDataAsync();

try
{
    using var tabServices = new AppServices();
    var closedTab = tabServices.Tabs.Create("https://closed.example/");
    tabServices.Tabs.Close(closedTab);
    Check(closedTab.IsClosed, "closing a tab permanently cancels its browser lifetime");
    Check(!tabServices.Tabs.Items.Contains(closedTab), "closed tabs are removed after cancellation is marked");
    var firstTab = tabServices.Tabs.Create("https://first.example/");
    var secondTab = tabServices.Tabs.Create("https://second.example/");
    var thirdTab = tabServices.Tabs.Create("https://third.example/");
    tabServices.Tabs.Move(firstTab, 2);
    Check(tabServices.Tabs.Items.SequenceEqual(new[] { secondTab, thirdTab, firstTab }), "tab service preserves drag-and-drop reorder destinations");
    var research = tabServices.Workspaces.Create("Research");
    var researchFirst = tabServices.Tabs.Create("https://research-one.example/", workspaceId: research.Id);
    var researchSecond = tabServices.Tabs.Create("https://research-two.example/", workspaceId: research.Id);
    tabServices.Tabs.MoveWithinWorkspace(researchFirst, 1);
    Check(tabServices.Tabs.Items.Where(x => x.WorkspaceId == research.Id).SequenceEqual(new[] { researchSecond, researchFirst }), "workspace tab reorder preserves the visible workspace order");
    tabServices.Tabs.MoveToWorkspace(firstTab, research.Id);
    Check(firstTab.WorkspaceId == research.Id && tabServices.Tabs.Items.Where(x => x.WorkspaceId == research.Id).Last() == firstTab, "tabs move between workspaces without being closed");
}
catch (Exception ex) { Check(false, $"closed-tab lifetime test threw {ex.GetType().FullName}: {ex.Message}"); }

var source = """
// ==UserScript==
// @name Boundary test
// @match https://app.example.com/*
// @grant GM_xmlhttpRequest
// @connect api.example.com
// ==/UserScript==
""";
var script = new UserScriptService().Parse(source);
Check(script.Grants.SequenceEqual(new[] { "GM_xmlhttpRequest" }), "@grant parsed");
Check(script.Connects.SequenceEqual(new[] { "api.example.com" }), "@connect parsed");
Check(UserScriptPermissionPolicy.HasGrant(script, "GM_xmlhttpRequest", "GM.xmlHttpRequest"), "declared network grant accepted");
Check(UserScriptPermissionPolicy.CanConnect(script, "https://app.example.com/page", "https://api.example.com/data"), "declared connect host accepted");
Check(!UserScriptPermissionPolicy.CanConnect(script, "https://app.example.com/page", "https://evil.example.net/data"), "undeclared connect host rejected");
var authorization = new Dictionary<string, string> { [script.Id] = "isolated-test-authorization" };
var bootstrap = UserScriptRuntime.BuildBootstrap(new[] { script }, "bridge-test-token", authorization);
Check(bootstrap.Contains("isolated-test-authorization") && bootstrap.Contains("documentUrl:location.href"), "per-script authorization embedded in network bridge");
Check(bootstrap.Contains("__has('GM_xmlhttpRequest','GM.xmlHttpRequest')"), "grant-gated API bootstrap");
Check(bootstrap.Contains("GetValue(__zzzBridgeToken,__authorization,__id"), "per-script storage authorization embedded");
script.Grants = new List<string> { "none", "GM_xmlhttpRequest" };
Check(!UserScriptPermissionPolicy.HasGrant(script, "GM_xmlhttpRequest"), "@grant none is restrictive");

var adblock = new AdBlockRuleSet(new[] { "||tracker.example^", "@@||tracker.example/allowed^", "example.org/banner*" });
Check(adblock.ShouldBlock("https://sub.tracker.example/pixel"), "ABP domain rule");
Check(!adblock.ShouldBlock("https://tracker.example/allowed/image"), "ABP exception rule");
Check(adblock.ShouldBlock("https://example.org/banner-300.png"), "wildcard rule");

var resourceRules = new AdBlockRuleEngine(new[]
{
    "||assets.example.com/ad.js$script",
    "||assets.example.com/no-images^$~image",
    "||api.example.com/submit^$method=POST"
});
Check(resourceRules.ShouldBlock(Request("https://assets.example.com/ad.js", "https://www.example.com/", AdBlockResourceType.Script)), "ABP script resource included");
Check(!resourceRules.ShouldBlock(Request("https://assets.example.com/ad.js", "https://www.example.com/", AdBlockResourceType.Image)), "ABP non-script resource excluded");
Check(resourceRules.ShouldBlock(Request("https://assets.example.com/no-images/file.js", "https://www.example.com/", AdBlockResourceType.Script)), "ABP negated resource permits other types");
Check(!resourceRules.ShouldBlock(Request("https://assets.example.com/no-images/banner.png", "https://www.example.com/", AdBlockResourceType.Image)), "ABP negated resource excludes image");
Check(resourceRules.ShouldBlock(Request("https://api.example.com/submit", "https://www.example.com/", AdBlockResourceType.XmlHttpRequest, "POST")), "ABP method option included");
Check(!resourceRules.ShouldBlock(Request("https://api.example.com/submit", "https://www.example.com/", AdBlockResourceType.XmlHttpRequest, "GET")), "ABP method option excludes other methods");

var partyAndDomainRules = new AdBlockRuleEngine(new[]
{
    "||cdn.example.com/third-party.js$third-party",
    "||cdn.example.com/first-party.js$first-party",
    "||ads.vendor.example^$domain=news.example|~members.news.example"
});
Check(partyAndDomainRules.ShouldBlock(Request("https://cdn.example.com/third-party.js", "https://news.example.net/", AdBlockResourceType.Script)), "ABP third-party option blocks cross-site request");
Check(!partyAndDomainRules.ShouldBlock(Request("https://cdn.example.com/third-party.js", "https://www.example.com/", AdBlockResourceType.Script)), "ABP third-party option permits same-site request");
Check(partyAndDomainRules.ShouldBlock(Request("https://cdn.example.com/first-party.js", "https://www.example.com/", AdBlockResourceType.Script)), "ABP first-party option blocks same-site request");
Check(!partyAndDomainRules.ShouldBlock(Request("https://cdn.example.com/first-party.js", "https://news.example.net/", AdBlockResourceType.Script)), "ABP first-party option permits cross-site request");
Check(partyAndDomainRules.ShouldBlock(Request("https://ads.vendor.example/banner", "https://sports.news.example/article", AdBlockResourceType.Image)), "ABP included document domain");
Check(!partyAndDomainRules.ShouldBlock(Request("https://ads.vendor.example/banner", "https://members.news.example/article", AdBlockResourceType.Image)), "ABP excluded document domain");
Check(!partyAndDomainRules.ShouldBlock(Request("https://ads.vendor.example/banner", "https://unrelated.example/page", AdBlockResourceType.Image)), "ABP unmatched document domain");

var ordinaryExceptionRules = new AdBlockRuleEngine(new[]
{
    "||allow.example^",
    "@@||allow.example/path^"
});
Check(!ordinaryExceptionRules.ShouldBlock(Request("https://allow.example/path/image.png", "https://site.example/", AdBlockResourceType.Image)), "ABP ordinary exception overrides block");
Check(ordinaryExceptionRules.ShouldBlock(Request("https://allow.example/other/image.png", "https://site.example/", AdBlockResourceType.Image)), "ABP block applies outside exception");

var importantRules = new AdBlockRuleEngine(new[]
{
    "||ads.priority.example^$important",
    "@@||ads.priority.example/ordinary^",
    "@@||ads.priority.example/critical^$important"
});
Check(importantRules.ShouldBlock(Request("https://ads.priority.example/ordinary/banner.png", "https://site.example/", AdBlockResourceType.Image)), "ABP important block bypasses ordinary exception");
Check(importantRules.ShouldBlock(Request("https://ads.priority.example/critical/banner.png", "https://site.example/", AdBlockResourceType.Image)), "ABP important is block-only and bypasses every exception");

var badFilterRules = new AdBlockRuleEngine(new[]
{
    "||disabled.example^$script",
    "||disabled.example^$script,badfilter",
    "||disabled.example^$image"
});
Check(!badFilterRules.ShouldBlock(Request("https://disabled.example/app.js", "https://site.example/", AdBlockResourceType.Script)), "ABP badfilter disables matching rule");
Check(badFilterRules.ShouldBlock(Request("https://disabled.example/banner.png", "https://site.example/", AdBlockResourceType.Image)), "ABP badfilter does not disable different option set");
Check(badFilterRules.Statistics.NetworkBlockingRules == 1, "ABP badfilter excluded from active statistics");

var matchCaseBadFilterRules = new AdBlockRuleEngine(new[]
{
    "||CaseSensitive.example^$match-case",
    "||casesensitive.example^$match-case,badfilter"
});
Check(matchCaseBadFilterRules.ShouldBlock(Request("https://CaseSensitive.example/ad.js", "https://site.example/", AdBlockResourceType.Script)), "ABP badfilter preserves match-case pattern identity");
Check(!matchCaseBadFilterRules.ShouldBlock(Request("https://casesensitive.example/ad.js", "https://site.example/", AdBlockResourceType.Script)), "ABP match-case filter remains case-sensitive");

var cosmeticRules = new AdBlockRuleEngine(new[]
{
    "##.global-ad",
    "news.example##.promo",
    "news.example#@#.global-ad",
    "news.example,~shop.news.example##.section-ad"
});
var newsSelectors = cosmeticRules.GetCosmeticSelectors("https://www.news.example/article");
Check(newsSelectors.Contains(".promo") && newsSelectors.Contains(".section-ad") && !newsSelectors.Contains(".global-ad"), "ABP cosmetic domains and exception");
var shopSelectors = cosmeticRules.GetCosmeticSelectors("https://shop.news.example/");
Check(shopSelectors.Contains(".promo") && !shopSelectors.Contains(".section-ad") && !shopSelectors.Contains(".global-ad"), "ABP cosmetic excluded subdomain");
Check(cosmeticRules.GetCosmeticSelectors("https://elsewhere.example/").SequenceEqual(new[] { ".global-ad" }), "ABP generic cosmetic selector");
Check(cosmeticRules.GetCosmeticCss("https://elsewhere.example/").Contains(".global-ad{display:none!important;}"), "cosmetic CSS emitted safely");

var unsafeCosmeticRules = new AdBlockRuleEngine(new[]
{
    "news.example##body{display:block}",
    "news.example##+js(abort-current-inline-script)",
    "news.example##.bad/*comment*/",
    "news.example##.safe"
});
Check(unsafeCosmeticRules.GetCosmeticSelectors("https://news.example/").SequenceEqual(new[] { ".safe" }), "unsafe cosmetic selectors rejected");
Check(unsafeCosmeticRules.Statistics.IgnoredRules == 3, "unsafe cosmetic selectors counted as ignored");

// Unsupported domain/entity syntax must never be dropped in a way that turns a
// scoped remote rule into a global rule.
var unsupportedDomainRules = new AdBlockRuleEngine(new[]
{
    "||global-risk.example^$domain=tenant.*",
    "tenant.*##.global-risk"
});
Check(!unsupportedDomainRules.ShouldBlock(Request("https://global-risk.example/ad.js", "https://unrelated.example/", AdBlockResourceType.Script)), "unsupported network domain constraint does not broaden globally");
Check(!unsupportedDomainRules.GetCosmeticSelectors("https://unrelated.example/").Contains(".global-risk"), "unsupported cosmetic domain constraint does not broaden globally");

Check(AdBlockRuleEngine.CountFilterRules("\uFEFF[Adblock Plus 2.0]\r\n! title\r\n# comment\r\n\r\n||one.example^\r\nexample.org##.ad\r\n") == 2, "filter rule count ignores metadata and comments");
Check(!resourceRules.ShouldBlock(Request("ftp://assets.example.com/ad.js", "https://www.example.com/", AdBlockResourceType.Script)), "non-HTTP requests are not blocked");
Check(AdBlockWebView2Mapper.FromWebView2(Microsoft.Web.WebView2.Core.CoreWebView2WebResourceContext.Fetch) == AdBlockResourceType.XmlHttpRequest, "WebView2 fetch resource mapping");
Check(AdBlockWebView2Mapper.FromWebView2(Microsoft.Web.WebView2.Core.CoreWebView2WebResourceContext.Websocket) == AdBlockResourceType.WebSocket, "WebView2 websocket resource mapping");
Check(AdBlockWebView2Mapper.FromWebView2(Microsoft.Web.WebView2.Core.CoreWebView2WebResourceContext.Document, true) == AdBlockResourceType.Subdocument, "WebView2 subdocument resource mapping");
Check(MediaPlaybackPolicy.MustAllow(Microsoft.Web.WebView2.Core.CoreWebView2WebResourceContext.Media, "https://cdn.example/video", "https://site.example/"), "media responses bypass filter-list false positives");
Check(MediaPlaybackPolicy.MustAllow(Microsoft.Web.WebView2.Core.CoreWebView2WebResourceContext.Fetch, "https://rr4---sn.example.googlevideo.com/videoplayback?range=0-1", "https://www.youtube.com/watch?v=test"), "YouTube MSE playback relationship bypasses filter-list false positives");
Check(!MediaPlaybackPolicy.MustAllow(Microsoft.Web.WebView2.Core.CoreWebView2WebResourceContext.Fetch, "https://rr4---sn.example.googlevideo.com/videoplayback?range=0-1", "https://unrelated.example/"), "googlevideo bypass is scoped to YouTube documents");
Check(MediaPlaybackPolicy.MustAllow(Microsoft.Web.WebView2.Core.CoreWebView2WebResourceContext.Fetch, "https://upos-sz-mirror.bilivideo.com/upgcxcode/12/34/video.m4s?range=0-1", "https://www.bilibili.com/video/BV1test"), "Bilibili MSE playback relationship bypasses filter-list false positives");
Check(!MediaPlaybackPolicy.MustAllow(Microsoft.Web.WebView2.Core.CoreWebView2WebResourceContext.Fetch, "https://upos-sz-mirror.bilivideo.com/upgcxcode/12/34/video.m4s", "https://unrelated.example/"), "bilivideo bypass is scoped to Bilibili documents");
Check(!MediaPlaybackPolicy.MustAllow(Microsoft.Web.WebView2.Core.CoreWebView2WebResourceContext.Fetch, "https://upos-sz-mirror.bilivideo.com/ads/banner.js", "https://www.bilibili.com/video/BV1test"), "Bilibili bypass is limited to explicit media segments");
Check(ExternalPlayerLauncher.Quote("https://example.com/watch?v=1&list=2") == "\"https://example.com/watch?v=1&list=2\"", "external player URL is passed as one argument");
var encodedCssScript = AdBlockElementPicker.BuildApplyCssScript("</style><script>window.bad=true</script>");
Check(!encodedCssScript.Contains("</style>") && !encodedCssScript.Contains("<script>"), "cosmetic CSS is JSON-encoded before script injection");
var pickerBootstrap = (string?)typeof(AdBlockElementPicker).GetField("Bootstrap", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)?.GetRawConstantValue() ?? string.Empty;
Check(pickerBootstrap.Contains("chrome.webview.postMessage") && pickerBootstrap.Contains("zzz-adblock-picker"), "element picker reports targets from top-level documents and child frames");
await CheckAdBlockManagerValidationAsync();
await CheckAdBlockManagerUpdatesAsync();

// 2.2.2: the product version has a single source of truth. If the csproj
// version and AppVersion.Current ever drift apart this fails the build.
var assemblyVersion = typeof(AppVersion).Assembly.GetName().Version;
Check(assemblyVersion is not null &&
    $"{assemblyVersion!.Major}.{assemblyVersion.Minor}.{assemblyVersion.Build}" == AppVersion.Current,
    "assembly version and AppVersion.Current stay in lockstep");
Check(AppVersion.UserAgentProduct == "ZZZ/" + AppVersion.Current, "user-agent product token derives from the single version source");

// 2.3.0: WPF and WebView2 resolve the same configurable action table.
var shortcutSettings = new AppSettings();
Check(ShortcutRouter.TryResolve(shortcutSettings, Key.N, ModifierKeys.Control | ModifierKeys.Shift, out var privateAction, out _) && privateAction == BrowserActionIds.NewPrivateTab,
    "default shortcut resolves its stable action identifier");
Check(ShortcutRouter.TryResolve(shortcutSettings, Key.D5, ModifierKeys.Control, out var numberAction, out var selectedNumber) && numberAction == BrowserActionIds.SelectTabNumber && selectedNumber == 5,
    "numbered tab shortcut preserves its requested tab");
Check(!ShortcutRouter.TryResolve(shortcutSettings, Key.T, ModifierKeys.Control | ModifierKeys.Alt, out _, out _),
    "shortcut modifiers use exact matching");
shortcutSettings.Shortcuts.First(x => x.ActionId == BrowserActionIds.ReaderMode).Gesture = "Alt+R";
Check(ShortcutRouter.TryResolve(shortcutSettings, Key.R, ModifierKeys.Alt, out var readerAction, out _) && readerAction == BrowserActionIds.ReaderMode &&
    !ShortcutRouter.TryResolve(shortcutSettings, Key.F9, ModifierKeys.None, out _, out _),
    "custom shortcut replaces the previous binding");
Check(ShortcutRouter.FindDuplicateGesture(new[]
{
    new ShortcutSetting { ActionId = BrowserActionIds.NewTab, Gesture = "Ctrl+T" },
    new ShortcutSetting { ActionId = BrowserActionIds.CloseTab, Gesture = "Ctrl+T" }
}) == "Ctrl+T", "duplicate custom shortcuts are rejected before saving");
shortcutSettings.Menu.First(x => x.ActionId == BrowserActionIds.Settings).Visible = false;
BrowserActionCatalog.Normalize(shortcutSettings);
Check(shortcutSettings.Menu.First(x => x.ActionId == BrowserActionIds.Settings).Visible,
    "settings recovery entry cannot be hidden by imported configuration");

// 2.3.1: reader mode keeps inline typography and uses an isolated canvas.
var readerScript = (string?)typeof(BrowserTabViewModel).GetField("ReaderEnableScript", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)?.GetRawConstantValue() ?? string.Empty;
Check(readerScript.Contains("'SPAN'") && readerScript.Contains("#__zzzReaderMode span{display:inline!important}"),
    "reader mode preserves inline spans instead of splitting sentences into block elements");
Check(readerScript.Contains("html.__zzzReaderActive>body{display:none!important}") && readerScript.Contains("document.documentElement.appendChild(overlay)"),
    "reader canvas is isolated from the source page layout and styles");
Check(readerScript.Contains("paragraphText+paragraphs*90") && readerScript.Contains("characters<200"),
    "reader extraction scores real paragraphs and retains shorter articles");

// 2.3.2: right-click adblock picker does not occlude native or site menus.
Check(!AdBlockElementPicker.ShouldShowContextMenu(false, true), "disabling adblock disables the adblock context menu");
Check(!AdBlockElementPicker.ShouldShowContextMenu(true, false), "context menu toggle disables the adblock context menu");
Check(AdBlockElementPicker.ShouldShowContextMenu(true, true), "enabled adblock with context menu toggle shows the entry");
Check(pickerBootstrap.Contains("fallback:false") && pickerBootstrap.Contains("!event.defaultPrevented || !event.shiftKey"),
    "element picker only triggers fallback context menu on explicit Shift+Right-Click when native menu is blocked");

// 2.3.2: userscript matcher, runtime APIs, and menu command authorization.
var compatSource = """
// ==UserScript==
// @name Compat Test
// @match http*://*.bilibili.com/*
// @match /^https?:\/\/(www\.)?example\.org\/app\//
// @exclude-match https://live.bilibili.com/*
// @grant GM_registerMenuCommand
// @grant GM_unregisterMenuCommand
// @grant GM_getValue
// @grant GM_setValue
// @grant GM_addElement
// @run-at document-body
// ==/UserScript==
""";
var compatScript = new UserScriptService().Parse(compatSource);
Check(UserScriptMatcher.IsMatch(compatScript, "https://www.bilibili.com/video/BV1xx"), "http* and *. subdomain pattern matches HTTPS site");
Check(UserScriptMatcher.IsMatch(compatScript, "http://bilibili.com/"), "http* and *. subdomain pattern matches HTTP apex domain");
Check(!UserScriptMatcher.IsMatch(compatScript, "https://evil.example/?q=bilibili.com/"), "host subdomain wildcard cannot match query string");
Check(!UserScriptMatcher.IsMatch(compatScript, "https://live.bilibili.com/123"), "@exclude-match excludes matching URLs");
Check(UserScriptMatcher.IsMatch(compatScript, "https://www.example.org/app/home"), "regex literal @match pattern matches target URL");
Check(UserScriptMatcher.MatchPattern("https://example.com/*.js", "https://example.com/a/b.js"), "path wildcard matches nested paths");
Check(compatScript.MetaBlock.Contains("@name Compat Test"), "GM_info.scriptMetaStr preserves metadata header block");

var compatAuth = new Dictionary<string, string> { [compatScript.Id] = "compat-auth-token" };
var compatBootstrap = UserScriptRuntime.BuildBootstrap(new[] { compatScript }, "compat-bridge-token", compatAuth);
Check(!compatBootstrap.StartsWith("(()=>{'use strict';", StringComparison.Ordinal), "userscript bootstrap does not force strict mode on legacy scripts");
Check(compatBootstrap.Contains("GM_registerMenuCommand") && compatBootstrap.Contains("GM_unregisterMenuCommand") &&
      compatBootstrap.Contains("GM_addElement") && compatBootstrap.Contains("GM_addValueChangeListener") &&
      compatBootstrap.Contains("GM_getResourceText") && compatBootstrap.Contains("zzz-userscript-menu-invoke") &&
      compatBootstrap.Contains("const unsafeWindow=window"),
    "userscript runtime exposes Tampermonkey-compatible menu, DOM, listener, resource, and unsafeWindow APIs");
Check(compatBootstrap.Contains(""".replace(/\*\\\./g,'(?:[^/]+\\.)?').replace(/\*/g,'[^/]*')""") &&
      compatBootstrap.Contains(""".replace(/\*/g,'.*')""") &&
      !compatBootstrap.Contains("""\\\*"""),
    "userscript __glob regex replaces unescaped wildcards cleanly without double-escaping");

var menuBridge = new UserScriptBridge(persistent: false);
var menuBroker = new UserScriptNetworkBroker(null!, new SettingsService());
menuBridge.AttachNetwork(menuBroker);
var menuTokens = menuBroker.ConfigurePolicies(new[] { compatScript });
var rejectedUnauthorizedCommand = false;
try { menuBridge.RegisterMenuCommand("wrong-token", menuTokens[compatScript.Id], compatScript.Id, "cmd1", "Settings"); }
catch (UnauthorizedAccessException) { rejectedUnauthorizedCommand = true; }
Check(rejectedUnauthorizedCommand, "userscript menu registration rejects invalid bridge token");
menuBridge.RegisterMenuCommand(menuBridge.SecretForBootstrap, menuTokens[compatScript.Id], compatScript.Id, "cmd1", "Open Settings");
menuBridge.RegisterMenuCommand(menuBridge.SecretForBootstrap, menuTokens[compatScript.Id], compatScript.Id, "cmd1", "Updated Settings");
Check(menuBridge.GetMenuCommands().Count == 1 && menuBridge.GetMenuCommands()[0].Caption == "Updated Settings",
    "userscript menu registration upserts by command id");
menuBridge.UnregisterMenuCommand(menuBridge.SecretForBootstrap, menuTokens[compatScript.Id], compatScript.Id, "cmd1");
Check(menuBridge.GetMenuCommands().Count == 0, "userscript menu unregistration removes command");

// 2.3.2: expanded Bilibili playback protection, dark mode reset, favicon resolution, and menu normalization.
Check(MediaPlaybackPolicy.MustAllow(Microsoft.Web.WebView2.Core.CoreWebView2WebResourceContext.Fetch, "https://cn-test.bilivideo.cn/v1/resource/123.m4s", "https://www.bilibili.com/video/BV1test"),
    "Bilibili bilivideo.cn resource playback bypasses adblock false positives");
Check(MediaPlaybackPolicy.MustAllow(Microsoft.Web.WebView2.Core.CoreWebView2WebResourceContext.Fetch, "https://upos-sz.bilivideo.com/dspxcode/1/video.mp4", "https://www.bilibili.com/bangumi/play/ep1"),
    "Bilibili mp4 bangumi playback bypasses adblock false positives");
Check(!MediaPlaybackPolicy.MustAllow(Microsoft.Web.WebView2.Core.CoreWebView2WebResourceContext.Fetch, "https://cn-test.bilivideo.cn/ads/banner.js", "https://www.bilibili.com/video/BV1test"),
    "Bilibili bilivideo.cn bypass stays scoped to media files");
Check(WebDarkModeService.ResetScript.Contains("zzz-strong-dark-style") && WebDarkModeService.ResetScript.Contains("zzzSmartDark"),
    "dark mode reset script clears injected dark overrides when switching back to light");

var smallPngPixels = Enumerable.Repeat((byte)0x7F, 16 * 16 * 4).ToArray();
var smallPngBitmap = System.Windows.Media.Imaging.BitmapSource.Create(16, 16, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, smallPngPixels, 16 * 4);
var smallPngEncoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
smallPngEncoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(smallPngBitmap));
using (var smallPngStream = new MemoryStream())
{
    smallPngEncoder.Save(smallPngStream);
    smallPngStream.Position = 0;
    var decodedSmall = await new FaviconCacheService().CaptureAsync("https://small-favicon.example/", smallPngStream, persist: false) as System.Windows.Media.Imaging.BitmapSource;
    Check(decodedSmall?.PixelWidth == 16 && decodedSmall.PixelHeight == 16, "16px favicons retain native pixel dimensions instead of being upscaled");
}

var emptyMenuSettings = new AppSettings { Menu = new List<MenuActionSetting>() };
BrowserActionCatalog.Normalize(emptyMenuSettings);
Check(emptyMenuSettings.Menu.Any(x => x.ActionId == BrowserActionIds.Settings && x.Visible) &&
      emptyMenuSettings.Menu.Any(x => x.ActionId == BrowserActionIds.RestoreInterface && x.Visible) &&
      emptyMenuSettings.Menu.Any(x => x.ActionId == BrowserActionIds.CompactMode) &&
      emptyMenuSettings.Menu.Any(x => x.ActionId == BrowserActionIds.AutoHideAddressBar),
    "menu normalization restores mandatory recovery entries and includes compact/auto-hide actions");
Check(AppVersion.Current == "2.3.3", "product version is bumped to 2.3.3");

// 2.3.3: compact mode metrics, auto-hide address bar, fullscreen binding safety,
// reopen-closed-tab CanExecute state, dark-mode observer cleanup, and shortcut overlap detection.
Check(ShortcutRouter.FindDuplicateGesture(new[]
{
    new ShortcutSetting { ActionId = BrowserActionIds.SelectTabNumber, Gesture = "Ctrl+1-9" },
    new ShortcutSetting { ActionId = BrowserActionIds.NewTab, Gesture = "Ctrl+1" }
}) == "Ctrl+1", "shortcut conflict check catches single-digit overlap with Ctrl+1-9");

Check(WebDarkModeService.ForceScript.Contains("__zzzStrongDarkObserver") &&
      WebDarkModeService.ForceScript.Contains("__zzzStrongDarkRestorers") &&
      WebDarkModeService.ResetScript.Contains("__zzzStrongDarkObserver.disconnect()") &&
      WebDarkModeService.ResetScript.Contains("zzzForceDark"),
    "force dark mode tracks its observer and inline overrides so reset cleanly restores light pages");

try
{
    using var chromeServices = new AppServices();
    chromeServices.Workspaces.Items.Add(new WorkspaceDefinition { Id = "default", Name = "Default" });
    chromeServices.Workspaces.SetActive("default");
    var chromeVm = new MainViewModel(chromeServices);
    var normalTabBarHeight = chromeVm.HorizontalTabBarHeight;
    var normalAddressHeight = chromeVm.AddressBarHeight;
    var normalVerticalWidth = chromeVm.VerticalTabBarWidth;
    var normalVerticalHeight = chromeVm.VerticalTabHeight;

    chromeServices.Settings.Current.Ui.CompactMode = true;
    chromeVm.RefreshChromeLayout();
    Check(chromeVm.IsCompactMode &&
          chromeVm.HorizontalTabBarHeight < normalTabBarHeight &&
          chromeVm.AddressBarHeight < normalAddressHeight &&
          chromeVm.VerticalTabHeight < normalVerticalHeight &&
          chromeVm.VerticalTabBarWidth < normalVerticalWidth,
        "compact mode shrinks horizontal tab bar, address bar, and vertical sidebar dimensions");

    chromeServices.Settings.Current.Ui.VerticalTabsCollapsed = true;
    chromeVm.RefreshChromeLayout();
    Check(!chromeVm.AreVerticalTabsExpanded && chromeVm.VerticalTabBarWidth == 48,
        "collapsed vertical tab bar narrows cleanly in compact mode");

    chromeServices.Settings.Current.Ui.AutoHideAddressBar = true;
    chromeVm.RefreshChromeLayout();
    Check(!chromeVm.ShowToolbarBar && chromeVm.ShowAutoHideToolbarTrigger,
        "auto-hide address bar collapses the toolbar into the top reveal trigger");
    chromeVm.IsAutoHideToolbarRevealed = true;
    Check(chromeVm.ShowToolbarBar && !chromeVm.ShowAutoHideToolbarTrigger,
        "revealing auto-hide address bar shows the toolbar and hides the trigger");

    chromeServices.Settings.Current.Ui.UseVerticalTabs = true;
    chromeVm.RefreshChromeLayout();
    chromeVm.IsFullscreen = true;
    Check(!chromeVm.ShowVerticalTabBar && !chromeVm.ShowHorizontalTabBar && !chromeVm.ShowToolbarBar && !chromeVm.ShowAutoHideToolbarTrigger && !chromeVm.ShowStatusBar,
        "fullscreen hides all browser chrome through view-model state");
    chromeVm.IsFullscreen = false;
    Check(chromeVm.ShowVerticalTabBar && chromeVm.ShowStatusBar && chromeVm.ShowAutoHideToolbarTrigger,
        "exiting fullscreen restores tab bar, status bar, and auto-hide trigger without breaking bindings");

    Check(!chromeVm.CanReopenClosedTab && !chromeVm.ReopenClosedTabCommand.CanExecute(null),
        "reopen-closed-tab command starts disabled when no public tab has been closed");
    chromeVm.CreateTab("https://reopen-context.example/");
    var tabToClose = chromeVm.SelectedTab!;
    chromeVm.CloseTabCommand.Execute(tabToClose);
    Check(chromeVm.CanReopenClosedTab && chromeVm.ReopenClosedTabCommand.CanExecute(null),
        "closing a public tab enables the reopen-closed-tab command for tab context menus");
    chromeVm.ReopenClosedTabCommand.Execute(null);
    Check(chromeVm.SelectedTab?.Url == "https://reopen-context.example/" && !chromeVm.CanReopenClosedTab,
        "executing reopen-closed-tab restores the last closed page and updates command state");
}
catch (Exception ex) { Check(false, $"2.3.3 chrome/reopen VM test threw {ex.GetType().FullName}: {ex.Message}"); }

CheckCollapsedVerticalTabWpfInteraction();

// 2.2.2: closed public tabs can be reopened; private tabs and the built-in
// start page must never enter the reopen list.
try
{
    using var reopenServices = new AppServices();
    var privateTab = reopenServices.Tabs.Create("https://private.example/", isPrivate: true);
    var startTab = reopenServices.Tabs.Create(BrowserHome.StartPageUrl);
    var invalidTab = reopenServices.Tabs.Create("not a URL");
    reopenServices.Tabs.Close(privateTab);
    reopenServices.Tabs.Close(startTab);
    reopenServices.Tabs.Close(invalidTab);
    Check(reopenServices.Tabs.RecentlyClosed.Count == 0, "private, start-page, and invalid tabs never enter the recently closed list");
    var firstClosed = reopenServices.Tabs.Create("https://reopen-one.example/");
    var secondClosed = reopenServices.Tabs.Create("https://reopen-two.example/");
    reopenServices.Tabs.Close(firstClosed);
    reopenServices.Tabs.Close(secondClosed);
    Check(reopenServices.Tabs.RecentlyClosed.Count == 2, "closing public tabs records them for reopen");
    Check(reopenServices.Tabs.PopRecentlyClosed()?.Url == "https://reopen-two.example/", "reopen returns the most recently closed tab first");
    Check(reopenServices.Tabs.PopRecentlyClosed()?.Url == "https://reopen-one.example/", "reopen keeps LIFO order");
    Check(reopenServices.Tabs.PopRecentlyClosed() is null, "an exhausted reopen list returns nothing");
    for (var i = 0; i < 30; i++) reopenServices.Tabs.Close(reopenServices.Tabs.Create($"https://bulk.example/{i}"));
    Check(reopenServices.Tabs.RecentlyClosed.Count == 25 && reopenServices.Tabs.RecentlyClosed[24].Url == "https://bulk.example/29",
        "the reopen list is bounded and keeps the newest entries");
}
catch (Exception ex) { Check(false, $"recently closed tab test threw {ex.GetType().FullName}: {ex.Message}"); }

// 2.2.2: download start hardening.
Check(DownloadService.BuildExternalArguments("{url}", "https://example.com/file.bin") == "\"https://example.com/file.bin\"",
    "external downloader receives the URL as one quoted argument");
Check(DownloadService.BuildExternalArguments("--dir C:\\Media", "https://example.com/a?b=1") == "--dir C:\\Media \"https://example.com/a?b=1\"",
    "argument templates without {url} still receive the download URL");
Check(DownloadService.BuildExternalArguments("{url}", "https://example.com/\"quote") == "\"https://example.com/%22quote\"",
    "embedded quotes cannot break out of the external command line");
Check(DownloadService.BuildExternalArguments(null, "https://example.com/x") == "\"https://example.com/x\"",
    "an empty argument template still passes the URL");
var fallbackDownloadFolder = DownloadService.ResolveWritableFolder("Q:\\definitely\\missing\\<>|invalid");
Check(!string.IsNullOrWhiteSpace(fallbackDownloadFolder) && Directory.Exists(fallbackDownloadFolder),
    "an invalid configured download folder falls back to a writable location");
var isolatedDownloadFolder = Path.Combine(Path.GetTempPath(), "ZZZ.DownloadTests", Guid.NewGuid().ToString("N"));
try
{
    Check(DownloadService.ResolveWritableFolder(isolatedDownloadFolder) == Path.GetFullPath(isolatedDownloadFolder) && Directory.Exists(isolatedDownloadFolder),
        "a valid configured download folder is created and used as-is");
}
finally { try { Directory.Delete(isolatedDownloadFolder, true); } catch { } }

await CheckHistoryBatchingAsync();

if (failures.Count > 0)
{
    Console.Error.WriteLine("Boundary tests failed:");
    foreach (var failure in failures) Console.Error.WriteLine(" - " + failure);
    return 1;
}

Console.WriteLine("All ZZZ boundary tests passed (" + passed + ").");
return 0;

void Check(bool condition, string name)
{
    if (condition) passed++;
    else failures.Add(name);
}

AdBlockRequestContext Request(string url, string documentUrl, AdBlockResourceType resourceType, string method = "GET") => new()
{
    Url = url,
    DocumentUrl = documentUrl,
    ResourceType = resourceType,
    Method = method
};

async Task CheckAdBlockManagerValidationAsync()
{
    var rootField = typeof(AppPaths).GetField("<Root>k__BackingField", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
    if (rootField is null)
    {
        Check(false, "ad-block update tests can isolate the data directory");
        return;
    }

    var originalRoot = (string)rootField.GetValue(null)!;
    var isolatedRoot = Path.Combine(Path.GetTempPath(), "ZZZ.BoundaryTests", Guid.NewGuid().ToString("N"));
    AdBlockManager? manager = null;
    try
    {
        rootField.SetValue(null, isolatedRoot);
        var adblockDirectory = Path.Combine(isolatedRoot, "adblock");
        Directory.CreateDirectory(adblockDirectory);
        var customRulesPath = Path.Combine(adblockDirectory, "custom-rules.txt");
        using (var oversized = new FileStream(customRulesPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            oversized.SetLength(8L * 1024 * 1024 + 1);

        var constructor = typeof(AdBlockManager).GetConstructors().Single();
        manager = (AdBlockManager)constructor.Invoke(new object?[] { null });
        await manager.LoadAsync();
        Check(!string.IsNullOrWhiteSpace(manager.LastLoadError) && new FileInfo(customRulesPath).Length == 8L * 1024 * 1024 + 1,
            "oversized custom rule file is preserved on load failure");

        var httpRejected = false;
        try { await manager.AddCustomSubscriptionAsync("Unsafe", "http://filters.example/list.txt"); }
        catch (ArgumentException) { httpRejected = true; }
        Check(httpRejected, "ad-block subscriptions require HTTPS");

        var overwriteRejected = false;
        try { await manager.SaveConfigurationAsync(manager.GetConfigurationSnapshot(), manager.CustomRules); }
        catch (InvalidOperationException) { overwriteRejected = true; }
        Check(overwriteRejected && new FileInfo(customRulesPath).Length == 8L * 1024 * 1024 + 1,
            "unreadable custom rule file cannot be silently overwritten");
    }
    finally
    {
        manager?.Dispose();
        rootField.SetValue(null, originalRoot);
        try { if (Directory.Exists(isolatedRoot)) Directory.Delete(isolatedRoot, true); } catch { }
    }
}

async Task CheckSessionJournalAsync()
{
    var rootField = typeof(AppPaths).GetField("<Root>k__BackingField", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
    if (rootField is null)
    {
        Check(false, "session journal tests can isolate the data directory");
        return;
    }
    var originalRoot = (string)rootField.GetValue(null)!;
    var isolatedRoot = Path.Combine(Path.GetTempPath(), "ZZZ.SessionTests", Guid.NewGuid().ToString("N"));
    try
    {
        rootField.SetValue(null, isolatedRoot);
        Directory.CreateDirectory(isolatedRoot);
        var service = new SessionService();
        var writes = new[] { "https://one.example/", "https://two.example/", "https://final.example/" }
            .Select(url => service.SaveAsync(new[] { (url, false) })).ToArray();
        await Task.WhenAll(writes);
        var persisted = System.Text.Json.JsonSerializer.Deserialize<List<string>>(File.ReadAllText(AppPaths.Session));
        Check(persisted?.SequenceEqual(new[] { "https://final.example/" }) == true, "latest queued session snapshot wins concurrent writes");

        File.WriteAllText(AppPaths.Session, "[\"https://old.example/\"]");
        File.WriteAllText(AppPaths.Session + ".tmp", "[\"https://recovered.example/\"]");
        File.SetLastWriteTimeUtc(AppPaths.Session, DateTime.UtcNow.AddMinutes(-2));
        File.SetLastWriteTimeUtc(AppPaths.Session + ".tmp", DateTime.UtcNow);
        var recovered = new SessionService();
        await recovered.LoadAsync();
        Check(recovered.Urls.SequenceEqual(new[] { "https://recovered.example/" }), "complete newer pre-2.0 session temporary file is recovered");

        await recovered.ClearAsync();
        Check(!File.Exists(AppPaths.Session) && !Directory.EnumerateFiles(isolatedRoot, "session.json*.tmp").Any(), "disabling session recording clears journal and temporary files");
    }
    finally
    {
        rootField.SetValue(null, originalRoot);
        try { if (Directory.Exists(isolatedRoot)) Directory.Delete(isolatedRoot, true); } catch { }
    }
}

async Task CheckProtectedBrowserDataAsync()
{
    var rootField = typeof(AppPaths).GetField("<Root>k__BackingField", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
    if (rootField is null)
    {
        Check(false, "protected browser data tests can isolate the data directory");
        return;
    }

    var originalRoot = (string)rootField.GetValue(null)!;
    var isolatedRoot = Path.Combine(Path.GetTempPath(), "ZZZ.ProtectedDataTests", Guid.NewGuid().ToString("N"));
    try
    {
        rootField.SetValue(null, isolatedRoot);
        Directory.CreateDirectory(isolatedRoot);

        var legacyBookmarks = new List<Bookmark>
        {
            new() { Title = "Private bookmark", Url = "https://bookmark-secret.example/" }
        };
        File.WriteAllText(AppPaths.LegacyBookmarks, System.Text.Json.JsonSerializer.Serialize(legacyBookmarks));
        var bookmarks = new BookmarkService();
        await bookmarks.LoadAsync();
        Check(bookmarks.Items.Single().Url == "https://bookmark-secret.example/", "legacy plaintext bookmarks migrate without data loss");
        Check(File.Exists(AppPaths.Bookmarks) && !File.Exists(AppPaths.LegacyBookmarks), "bookmark migration replaces the plaintext JSON file");
        Check(!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(AppPaths.Bookmarks)).Contains("bookmark-secret.example"), "bookmark URLs are not readable in the protected file");
        var reloadedBookmarks = new BookmarkService();
        await reloadedBookmarks.LoadAsync();
        Check(reloadedBookmarks.Items.Single().Title == "Private bookmark", "DPAPI-protected bookmarks reload for the current Windows user");

        var legacyHistory = new List<HistoryEntry>
        {
            new() { Title = "Private history", Url = "https://history-secret.example/" }
        };
        File.WriteAllText(AppPaths.LegacyHistory, System.Text.Json.JsonSerializer.Serialize(legacyHistory));
        var history = new HistoryService();
        await history.LoadAsync();
        Check(history.Items.Single().Url == "https://history-secret.example/", "legacy plaintext history migrates without data loss");
        Check(File.Exists(AppPaths.History) && !File.Exists(AppPaths.LegacyHistory), "history migration replaces the plaintext JSON file");
        Check(!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(AppPaths.History)).Contains("history-secret.example"), "history URLs are not readable in the protected file");
        var reloadedHistory = new HistoryService();
        await reloadedHistory.LoadAsync();
        Check(reloadedHistory.Items.Single().Title == "Private history", "DPAPI-protected history reloads for the current Windows user");

        var workspaces = new WorkspaceService();
        await workspaces.LoadAsync();
        var defaultWorkspace = workspaces.Active;
        var research = workspaces.Create("Research");
        await workspaces.SaveSnapshotAsync(new (string Url, bool IsPrivate, string WorkspaceId)[]
        {
            ("https://default-workspace-secret.example/", false, defaultWorkspace.Id),
            ("https://research-workspace-secret.example/", false, research.Id),
            ("https://private-workspace-secret.example/", true, research.Id),
            (BrowserHome.StartPageUrl, false, research.Id)
        }, research.Id);
        Check(!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(AppPaths.Workspaces)).Contains("workspace-secret.example"), "workspace tab URLs are DPAPI-protected at rest");
        var reloadedWorkspaces = new WorkspaceService();
        await reloadedWorkspaces.LoadAsync();
        var restoredTabs = reloadedWorkspaces.RestoreTabs();
        Check(reloadedWorkspaces.Items.Count == 2 && reloadedWorkspaces.Active.Name == "Research", "workspace names and active workspace persist");
        Check(restoredTabs.Count == 2 && restoredTabs.Any(x => x.WorkspaceId == defaultWorkspace.Id) && restoredTabs.Any(x => x.WorkspaceId == research.Id), "workspace restore keeps public tabs grouped and excludes private or start-page tabs");

        byte[] faviconBytes;
        var faviconPixels = Enumerable.Repeat((byte)0xCC, 16 * 16 * 4).ToArray();
        var faviconBitmap = System.Windows.Media.Imaging.BitmapSource.Create(16, 16, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, faviconPixels, 16 * 4);
        var faviconEncoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        faviconEncoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(faviconBitmap));
        using (var encodedFavicon = new MemoryStream())
        {
            faviconEncoder.Save(encodedFavicon);
            faviconBytes = encodedFavicon.ToArray();
        }
        var faviconCache = new FaviconCacheService();
        using (var faviconStream = new MemoryStream(faviconBytes, false))
            await faviconCache.CaptureAsync("https://favicon-secret.example/path", faviconStream, persist: true);
        var faviconFile = Directory.GetFiles(AppPaths.Favicons, "*.dat").Single();
        Check(!File.ReadAllBytes(faviconFile).Take(8).SequenceEqual(faviconBytes.Take(8)), "favicon cache files are DPAPI-protected instead of storing raw PNG data");
        Check(new FaviconCacheService().GetCached("https://favicon-secret.example/other") is not null, "protected favicon cache reloads by site origin for bookmarks and history");
        Check(new FaviconCacheService().GetCached("http://favicon-secret.example/other") is null, "favicon cache is isolated by full origin instead of leaking icons across HTTP and HTTPS sites");
        Check(FaviconCacheService.FallbackLetter("Example", "https://www.example.com/") == "E", "missing favicons use a restrained site letter instead of a decorative fake icon");

        var smallRed = Enumerable.Range(0, 16 * 16).SelectMany(_ => new byte[] { 0, 0, 255, 255 }).ToArray();
        var largeBlue = Enumerable.Range(0, 64 * 64).SelectMany(_ => new byte[] { 255, 0, 0, 255 }).ToArray();
        var smallFrame = System.Windows.Media.Imaging.BitmapSource.Create(16, 16, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, smallRed, 16 * 4);
        var largeFrame = System.Windows.Media.Imaging.BitmapSource.Create(64, 64, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, largeBlue, 64 * 4);
        var multiFrameEncoder = new System.Windows.Media.Imaging.TiffBitmapEncoder();
        multiFrameEncoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(smallFrame));
        multiFrameEncoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(largeFrame));
        using var multiFrameStream = new MemoryStream();
        multiFrameEncoder.Save(multiFrameStream);
        multiFrameStream.Position = 0;
        var preferredFavicon = await faviconCache.CaptureAsync("https://multiframe-favicon.example/", multiFrameStream, persist: false) as System.Windows.Media.Imaging.BitmapSource;
        var preferredPixels = new byte[preferredFavicon?.PixelWidth * preferredFavicon?.Format.BitsPerPixel / 8 ?? 0];
        preferredFavicon?.CopyPixels(new System.Windows.Int32Rect(0, 0, preferredFavicon.PixelWidth, 1), preferredPixels, preferredPixels.Length, 0);
        Check(preferredPixels.Length >= 4 && preferredPixels[0] > preferredPixels[2], "multi-frame favicons prefer the largest high-resolution frame instead of the first legacy frame");
        var highResolutionPixels = Enumerable.Repeat((byte)0xA5, 256 * 256 * 4).ToArray();
        var highResolutionFrame = System.Windows.Media.Imaging.BitmapSource.Create(256, 256, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, highResolutionPixels, 256 * 4);
        var highResolutionEncoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        highResolutionEncoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(highResolutionFrame));
        using var highResolutionStream = new MemoryStream();
        highResolutionEncoder.Save(highResolutionStream);
        highResolutionStream.Position = 0;
        var normalizedHighResolution = await faviconCache.CaptureAsync("https://high-resolution-favicon.example/", highResolutionStream, persist: false) as System.Windows.Media.Imaging.BitmapSource;
        Check(normalizedHighResolution?.PixelWidth == 128 && normalizedHighResolution.PixelHeight == 128,
            "favicon normalization retains 128px detail for high-DPI tab rendering");

        Check(AppPaths.PrivateWebViewRoot.StartsWith(isolatedRoot, StringComparison.OrdinalIgnoreCase), "private WebView data follows the selected data root");
    }
    finally
    {
        rootField.SetValue(null, originalRoot);
        try { if (Directory.Exists(isolatedRoot)) Directory.Delete(isolatedRoot, true); } catch { }
    }
}

async Task CheckHistoryBatchingAsync()
{
    var rootField = typeof(AppPaths).GetField("<Root>k__BackingField", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
    if (rootField is null)
    {
        Check(false, "history batching tests can isolate the data directory");
        return;
    }

    var originalRoot = (string)rootField.GetValue(null)!;
    var isolatedRoot = Path.Combine(Path.GetTempPath(), "ZZZ.HistoryBatchTests", Guid.NewGuid().ToString("N"));
    try
    {
        rootField.SetValue(null, isolatedRoot);
        Directory.CreateDirectory(isolatedRoot);

        var history = new HistoryService();
        await history.LoadAsync();
        for (var i = 0; i < 5; i++) await history.AddAsync("Entry " + i, "https://batch.example/" + i);
        Check(history.Items.Count == 5, "coalesced history additions are visible in memory immediately");
        Check(!File.Exists(AppPaths.History), "page visits no longer rewrite the encrypted history file on every navigation");
        await history.FlushAsync();
        Check(File.Exists(AppPaths.History), "the history flush persists batched additions");

        var reloaded = new HistoryService();
        await reloaded.LoadAsync();
        Check(reloaded.Items.Count == 5 && reloaded.Items[0].Url == "https://batch.example/4", "flushed history reloads newest-first without loss");

        await reloaded.RemoveAsync(reloaded.Items[0]);
        var afterRemove = new HistoryService();
        await afterRemove.LoadAsync();
        Check(afterRemove.Items.Count == 4, "deleting a history entry persists immediately without waiting for a flush");

        await afterRemove.AddAsync("Pending", "https://batch.example/pending");
        await afterRemove.ClearAsync();
        var afterClear = new HistoryService();
        await afterClear.LoadAsync();
        Check(afterClear.Items.Count == 0, "clearing history persists immediately and drops pending batched entries");
        await afterClear.FlushAsync();
        var afterClearFlush = new HistoryService();
        await afterClearFlush.LoadAsync();
        Check(afterClearFlush.Items.Count == 0, "a late flush after clearing cannot resurrect cleared history");
    }
    finally
    {
        rootField.SetValue(null, originalRoot);
        try { if (Directory.Exists(isolatedRoot)) Directory.Delete(isolatedRoot, true); } catch { }
    }
}

async Task CheckAdBlockManagerUpdatesAsync()
{
    var rootField = typeof(AppPaths).GetField("<Root>k__BackingField", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
    if (rootField is null)
    {
        Check(false, "ad-block update tests can isolate the data directory");
        return;
    }

    var originalRoot = (string)rootField.GetValue(null)!;
    var isolatedRoot = Path.Combine(Path.GetTempPath(), "ZZZ.BoundaryTests", Guid.NewGuid().ToString("N"));
    try
    {
        rootField.SetValue(null, isolatedRoot);
        var handler = new AdBlockUpdateTestHandler();
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
        using var manager = new AdBlockManager(client);
        await manager.LoadAsync();

        var valid = await manager.AddCustomSubscriptionAsync("Valid", "https://filters.example/valid.txt");
        var validResult = await manager.UpdateNowAsync(new[] { valid.Id });
        Check(validResult.Count == 1 && validResult[0].Outcome == AdBlockUpdateOutcome.Updated, "valid filter subscription update accepted");
        Check(manager.ShouldBlock(Request("https://updates-valid.example/ad.js", "https://site.example/", AdBlockResourceType.Script)), "updated subscription rules become active");

        var html = await manager.AddCustomSubscriptionAsync("HTML", "https://filters.example/error.html");
        var htmlResult = await manager.UpdateNowAsync(new[] { html.Id });
        Check(htmlResult.Count == 1 && htmlResult[0].Outcome == AdBlockUpdateOutcome.Failed, "HTML subscription response rejected");
        Check(!manager.ShouldBlock(Request("https://html-error.example/ad.js", "https://site.example/", AdBlockResourceType.Script)), "rejected HTML response does not replace active rules");

        var recovery = await manager.AddCustomSubscriptionAsync("Recovery", "https://filters.example/recovery.txt");
        var firstRecovery = await manager.UpdateNowAsync(new[] { recovery.Id });
        Check(firstRecovery.Single().Outcome == AdBlockUpdateOutcome.Updated, "subscription cache initially populated");
        var recoveryCache = Path.Combine(isolatedRoot, "adblock", "lists", "subscription-" + recovery.Id.ToLowerInvariant() + ".txt");
        File.Delete(recoveryCache);
        var missingCacheRecovery = await manager.UpdateNowAsync(new[] { recovery.Id });
        Check(missingCacheRecovery.Single().Outcome == AdBlockUpdateOutcome.Updated && File.Exists(recoveryCache), "missing conditional cache is recovered unconditionally");
        var notModified = await manager.UpdateNowAsync(new[] { recovery.Id });
        Check(notModified.Single().Outcome == AdBlockUpdateOutcome.NotModified, "usable subscription cache honors 304 response");

        await manager.UpdateNowAsync();
        Check(manager.GetConfigurationSnapshot().LastAutomaticUpdateCheckUtc.HasValue, "full manual update advances the automatic update interval");
    }
    finally
    {
        rootField.SetValue(null, originalRoot);
        try { if (Directory.Exists(isolatedRoot)) Directory.Delete(isolatedRoot, true); } catch { }
    }
}

void CheckCollapsedVerticalTabWpfInteraction()
{
    Exception? threadError = null;
    var okCollapsedClick = false;
    var okContextMenuReopen = false;
    var okFullscreenVisibilityPreserved = false;
    var okCompactRenderedHeights = false;
    var okAutoHideWpfVisibility = false;
    var okSettingsWindowLoads = false;
    var okHorizontalFaviconClick = false;
    var okLanguagesValid = false;

    var sta = new Thread(() =>
    {
        try
        {
            if (System.Windows.Application.Current is null)
            {
                var app = new ZZZ.App();
                app.InitializeComponent();
            }
            LocalizationService.Apply("zh-CN");

            // Verify all 10 language resource dictionaries load cleanly and contain 2.3.3 strings.
            var requiredKeys = new[] { "ReopenClosedTab", "CompactMode", "CompactModeHint", "AutoHideAddressBar", "AutoHideAddressBarHint", "RevealAddressBar" };
            okLanguagesValid = LocalizationService.Languages
                .Where(x => x.Code != "auto")
                .All(lang =>
                {
                    var dict = new System.Windows.ResourceDictionary
                    {
                        Source = new Uri($"/ZZZ;component/Resources/Languages/Strings.{lang.Code}.xaml", UriKind.Relative)
                    };
                    return requiredKeys.All(k => dict.Contains(k) && !string.IsNullOrWhiteSpace(dict[k]?.ToString()));
                });

            using var services = new AppServices();
            typeof(ZZZ.App).GetProperty("Services")?.SetValue(null, services);
            services.Workspaces.Items.Add(new WorkspaceDefinition { Id = "default", Name = "Default" });
            services.Workspaces.SetActive("default");
            services.Settings.Current.Ui.UseVerticalTabs = true;
            services.Settings.Current.Ui.VerticalTabsCollapsed = true;
            var vm = new MainViewModel(services);
            vm.CreateTab("https://alpha.example/");
            var alpha = vm.SelectedTab!;
            vm.CreateTab("https://beta.example/");
            var beta = vm.SelectedTab!;
            // Keep initial tab on start page so the offscreen test window does not launch WebView2 processes.
            vm.CreateTab(BrowserHome.StartPageUrl);

            var window = new ZZZ.MainWindow
            {
                DataContext = vm,
                ShowActivated = false,
                WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000
            };
            window.Show();
            window.UpdateLayout();

            // Locate the collapsed vertical tab item for `alpha` and invoke its full-tab button (which hosts the favicon).
            var verticalList = (System.Windows.Controls.ListBox)window.FindName("VerticalTabsList")!;
            verticalList.UpdateLayout();
            var alphaContainer = verticalList.ItemContainerGenerator.ContainerFromItem(alpha) as System.Windows.Controls.ListBoxItem;
            alphaContainer?.ApplyTemplate();
            alphaContainer?.UpdateLayout();
            var selectButton = alphaContainer is null ? null : FindDescendant<System.Windows.Controls.Button>(alphaContainer, b => b.Name == "VerticalSelectButton");
            var titleText = alphaContainer is null ? null : FindDescendant<System.Windows.Controls.TextBlock>(alphaContainer, t => t.Name == "VerticalTitleText");
            var closeButton = alphaContainer is null ? null : FindDescendant<System.Windows.Controls.Button>(alphaContainer, b => b.Name == "VerticalCloseButton");
            var tabGrid = alphaContainer is null ? null : FindDescendant<System.Windows.Controls.Grid>(alphaContainer, g => g.Name == "VerticalTabGrid");

            if (selectButton is not null &&
                selectButton.IsVisible &&
                titleText?.Visibility == System.Windows.Visibility.Collapsed &&
                closeButton?.Visibility == System.Windows.Visibility.Collapsed &&
                selectButton.Command is not null &&
                selectButton.Command.CanExecute(selectButton.CommandParameter))
            {
                selectButton.Command.Execute(selectButton.CommandParameter);
                okCollapsedClick = ReferenceEquals(vm.SelectedTab, alpha);
            }

            // Verify right-click context menu on a tab exposes ReopenClosedTab and executes cleanly.
            var reopenItem = tabGrid?.ContextMenu?.Items.OfType<System.Windows.Controls.MenuItem>()
                .FirstOrDefault(x => string.Equals(x.Tag as string, BrowserActionIds.ReopenClosedTab, StringComparison.OrdinalIgnoreCase));
            vm.CloseTabCommand.Execute(beta);
            if (reopenItem?.Command is not null && reopenItem.Command.CanExecute(reopenItem.CommandParameter))
            {
                reopenItem.Command.Execute(reopenItem.CommandParameter);
                okContextMenuReopen = vm.SelectedTab?.Url == "https://beta.example/";
            }

            // Verify compact mode actually reduces rendered TabBar and AddressBox heights in WPF layout,
            // and horizontal tab select button (wrapping favicon + title) switches tabs cleanly.
            services.Settings.Current.Ui.UseVerticalTabs = false;
            services.Settings.Current.Ui.CompactMode = false;
            vm.RefreshChromeLayout();
            window.UpdateLayout();
            var tabBar = (System.Windows.Controls.Border)window.FindName("TabBar")!;
            var addressBox = (System.Windows.Controls.TextBox)window.FindName("AddressBox")!;
            var horizontalList = (System.Windows.Controls.ListBox)window.FindName("HorizontalTabsList")!;
            horizontalList.UpdateLayout();
            var horizontalAlphaContainer = horizontalList.ItemContainerGenerator.ContainerFromItem(alpha) as System.Windows.Controls.ListBoxItem;
            horizontalAlphaContainer?.ApplyTemplate();
            horizontalAlphaContainer?.UpdateLayout();
            var horizontalSelectButton = horizontalAlphaContainer is null
                ? null
                : FindDescendant<System.Windows.Controls.Button>(horizontalAlphaContainer, b => b.Tag is not string);
            if (horizontalSelectButton?.Command is not null && horizontalSelectButton.Command.CanExecute(horizontalSelectButton.CommandParameter))
            {
                horizontalSelectButton.Command.Execute(horizontalSelectButton.CommandParameter);
                okHorizontalFaviconClick = ReferenceEquals(vm.SelectedTab, alpha);
            }
            var normalTabBarActual = tabBar.ActualHeight;
            var normalAddressActual = addressBox.ActualHeight;
            services.Settings.Current.Ui.CompactMode = true;
            vm.RefreshChromeLayout();
            window.UpdateLayout();
            okCompactRenderedHeights = normalTabBarActual >= 48 && tabBar.ActualHeight <= 35 &&
                normalAddressActual >= 39 && addressBox.ActualHeight <= 29;

            // Verify SettingsWindow instantiates cleanly with the new CompactMode / AutoHideAddressBar controls.
            var settingsWindow = new ZZZ.Views.SettingsWindow(vm);
            settingsWindow.Measure(new System.Windows.Size(1000, 740));
            okSettingsWindowLoads = settingsWindow.FindName("ShowToolbarCheck") is System.Windows.Controls.CheckBox &&
                settingsWindow.FindName("EnableAdBlockCheck") is System.Windows.Controls.CheckBox;

            // Verify auto-hide address bar toggles Toolbar vs ToolbarRevealTrigger in WPF visual tree.
            var toolbar = (System.Windows.Controls.Border)window.FindName("Toolbar")!;
            var revealTrigger = (System.Windows.Controls.Border)window.FindName("ToolbarRevealTrigger")!;
            services.Settings.Current.Ui.AutoHideAddressBar = true;
            vm.RefreshChromeLayout();
            window.UpdateLayout();
            var collapsedState = toolbar.Visibility == System.Windows.Visibility.Collapsed &&
                revealTrigger.Visibility == System.Windows.Visibility.Visible;
            vm.IsAutoHideToolbarRevealed = true;
            window.UpdateLayout();
            var revealedState = toolbar.Visibility == System.Windows.Visibility.Visible &&
                revealTrigger.Visibility == System.Windows.Visibility.Collapsed;
            okAutoHideWpfVisibility = collapsedState && revealedState;

            // Verify F11 fullscreen toggle does not wipe out XAML visibility bindings on VerticalTabBar/TabBar/Toolbar.
            services.Settings.Current.Ui.UseVerticalTabs = true;
            vm.RefreshChromeLayout();
            window.UpdateLayout();
            var verticalBar = (System.Windows.Controls.Border)window.FindName("VerticalTabBar")!;
            vm.IsFullscreen = true;
            window.UpdateLayout();
            var hiddenInFullscreen = verticalBar.Visibility == System.Windows.Visibility.Collapsed;
            vm.IsFullscreen = false;
            window.UpdateLayout();
            okFullscreenVisibilityPreserved = hiddenInFullscreen && verticalBar.Visibility == System.Windows.Visibility.Visible;

            // Switch back to start page and mark shutdown complete so the test window closes immediately.
            vm.CreateTab(BrowserHome.StartPageUrl);
            var shutdownField = typeof(ZZZ.MainWindow).GetField("_shutdownComplete", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            shutdownField?.SetValue(window, true);
            window.Close();
        }
        catch (Exception ex) { threadError = ex; }
    });
    sta.SetApartmentState(ApartmentState.STA);
    sta.Start();
    sta.Join(TimeSpan.FromSeconds(20));

    Check(threadError is null, threadError is null ? "WPF STA UI verification ran cleanly" : $"WPF STA UI test threw {threadError.GetType().FullName}: {threadError.Message}");
    Check(okLanguagesValid, "all 10 language dictionaries load cleanly and define 2.3.3 localized strings");
    Check(okCollapsedClick, "collapsed icon-only vertical tab button remains clickable and switches to the clicked tab");
    Check(okHorizontalFaviconClick, "horizontal tab select button wrapping favicon and title switches tabs");
    Check(okContextMenuReopen, "tab right-click context menu provides working ReopenClosedTab command");
    Check(okCompactRenderedHeights, "compact mode visibly shrinks rendered TabBar and AddressBox heights");
    Check(okAutoHideWpfVisibility, "auto-hide address bar toggles Toolbar and top reveal strip cleanly");
    Check(okFullscreenVisibilityPreserved, "toggling fullscreen preserves VerticalTabBar visibility bindings");
    Check(okSettingsWindowLoads, "SettingsWindow instantiates cleanly with live toolbar/adblock checkbox bindings");
}

static T? FindDescendant<T>(System.Windows.DependencyObject root, Func<T, bool> predicate) where T : System.Windows.DependencyObject
{
    for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
    {
        var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
        if (child is T match && predicate(match)) return match;
        var nested = FindDescendant(child, predicate);
        if (nested is not null) return nested;
    }
    return null;
}

sealed class AdBlockUpdateTestHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = request.RequestUri?.AbsolutePath ?? string.Empty;
        if (path.EndsWith("error.html", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(Response(request, HttpStatusCode.OK,
                "<!doctype html><html><body>||html-error.example^</body></html>", "text/html"));

        if (request.Headers.IfNoneMatch.Any())
            return Task.FromResult(Response(request, HttpStatusCode.NotModified, string.Empty, "text/plain"));

        var rule = path.EndsWith("recovery.txt", StringComparison.OrdinalIgnoreCase)
            ? "||updates-recovered.example^"
            : "||updates-valid.example^";
        var response = Response(request, HttpStatusCode.OK, "[Adblock Plus 2.0]\n" + rule + "\n", "text/plain");
        response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"boundary-v1\"");
        return Task.FromResult(response);
    }

    private static HttpResponseMessage Response(HttpRequestMessage request, HttpStatusCode status, string content, string mediaType) => new(status)
    {
        RequestMessage = request,
        Content = new StringContent(content, System.Text.Encoding.UTF8, mediaType)
    };
}
