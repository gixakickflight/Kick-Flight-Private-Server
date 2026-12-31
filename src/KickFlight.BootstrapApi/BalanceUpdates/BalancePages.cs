using System.Globalization;
using System.Net;
using System.Text;

namespace KickFlight.BootstrapApi.BalanceUpdates;

/// <summary>
/// The public "Balance changes" pages and the tabs they share with the announcements page. Script-free; the admin
/// preview is built by the same <see cref="PostPage"/> as the public permalink, only with other icon sources.
/// </summary>
public static class BalancePages
{
    public const string ListPath = "/updates/balance";
    public const string AnnouncementsPath = "/updates";
    /// <summary>The website, whose logo and links head the published announcements page.</summary>
    private const string Site = "https://kick-flight-fenix.us.ci";
    public const string ContentSecurityPolicy =
        "default-src 'none'; style-src 'unsafe-inline'; img-src 'self' " + Site + "; base-uri 'none'; form-action 'none'";
    private const int MaxUnknownNames = 50;

    private sealed record Ui(
        string Name, string Title, string Announcements, string Updated, string Empty, string Original, string All,
        string NotFound, string Unavailable, string Language, string Download);

    private static readonly Dictionary<string, Ui> Languages = new(StringComparer.Ordinal)
    {
        ["en"] = new("English", "Balance changes", "Announcements", "Updated on {0}",
            "No balance changes have been published yet. Check back soon.",
            "This post has not been translated yet, so it is shown in its original language.",
            "All balance changes", "This post is not available.",
            "Balance changes are temporarily unavailable.", "Language", "Download"),
        ["es"] = new("Español", "Cambios de equilibrio", "Anuncios", "Actualizado el {0}",
            "Todavía no se han publicado cambios de equilibrio. Vuelve pronto.",
            "Esta publicación aún no está traducida, así que se muestra en su idioma original.",
            "Todos los cambios de equilibrio", "Esta publicación no está disponible.",
            "Los cambios de equilibrio no están disponibles por el momento.", "Idioma", "Descargar"),
        ["ja"] = new("日本語", "バランス調整", "お知らせ", "更新日：{0}",
            "バランス調整のお知らせはまだありません。しばらくお待ちください。",
            "この記事はまだ翻訳されていないため、原文を表示しています。",
            "バランス調整の一覧", "この記事は表示できません。",
            "バランス調整は現在表示できません。", "言語", "ダウンロード"),
        ["zh"] = new("中文", "平衡性调整", "公告", "更新于 {0}",
            "目前还没有发布任何平衡性调整，敬请期待。",
            "本文尚未翻译，以下显示原文。",
            "全部平衡性调整", "无法显示该文章。",
            "平衡性调整暂时无法显示。", "语言", "下载"),
        ["pt"] = new("Português", "Mudanças de equilíbrio", "Anúncios", "Atualizado em {0}",
            "Nenhuma mudança de equilíbrio foi publicada ainda. Volte em breve.",
            "Esta publicação ainda não foi traduzida, por isso aparece no idioma original.",
            "Todas as mudanças de equilíbrio", "Esta publicação não está disponível.",
            "As mudanças de equilíbrio estão indisponíveis no momento.", "Idioma", "Baixar"),
    };

    /// <summary>The text of a post in one language, and why.</summary>
    /// <param name="State"><c>source</c>, a translation state, or <c>missing</c>.</param>
    private sealed record Selected(string Title, string Body, string Language, string State)
    {
        public bool Fallback => State is not ("source" or TranslationStates.Ready);
    }

    private sealed record UnknownName(string Name, object Suggestions);

    public sealed record Preview(string Html, object UnknownNames, string TranslationState);

    public static void MapBalancePages(this WebApplication app)
    {
        app.MapGet(ListPath, (HttpContext context, BalanceUpdatesService service) =>
        {
            var language = ResolveLanguage(context);
            try
            {
                return Html(context, ListPage(service.Catalog, Published(service), language, BalanceIcons.Url));
            }
            catch (BalanceRequestException ex)
            {
                return Html(context, MessagePage(language, Languages[language].Unavailable), ex.StatusCode);
            }
        });
        app.MapGet(ListPath + "/{id}", (HttpContext context, BalanceUpdatesService service, string id) =>
        {
            var language = ResolveLanguage(context);
            try
            {
                var post = service.Get(id);
                return IsPublic(post)
                    ? Html(context, PostPage(service.Catalog, post, post.Published!, language, BalanceIcons.Url))
                    : Html(context, MessagePage(language, Languages[language].NotFound), 404);
            }
            catch (BalanceRequestException ex)
            {
                var ui = Languages[language];
                return Html(context, MessagePage(language, ex.StatusCode == 404 ? ui.NotFound : ui.Unavailable), ex.StatusCode);
            }
        });
        app.MapGet("/updates/assets/{name}", (HttpContext context, string name) =>
        {
            if (BalanceIcons.Find(name) is not { } png) return Results.NotFound();
            context.Response.Headers.CacheControl = "public, max-age=86400";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            return Results.Bytes(png, "image/png");
        });
    }

    /// <summary>
    /// The preview of a saved post (<paramref name="id"/>) or of one not saved yet. Unsaved title and body replace
    /// the source-language text, which makes the stored translations outdated exactly as saving would.
    /// </summary>
    public static Preview PreviewPost(
        BalanceUpdatesService service, TimeProvider time, string? id, string? language, string? title, string? body,
        string? sourceLang)
    {
        var post = id is null ? null : service.Get(id);
        var content = post?.Working ?? new BalanceContent { SourceLang = sourceLang ?? "en" };
        var lang = language ?? content.SourceLang;
        if (!Languages.ContainsKey(lang) || !Languages.ContainsKey(content.SourceLang))
        {
            throw BalanceRequestException.Invalid("unsupported_language");
        }

        var unsaved = post is null || (title is not null && title != content.Title) || (body is not null && body != content.Body);
        content.Title = title ?? content.Title;
        content.Body = body ?? content.Body;
        var codes = new List<string>();
        if (content.Title.Length > BalanceUpdatesService.MaxTitleLength) codes.Add("title_too_long");
        if (content.Body.Length > BalanceUpdatesService.MaxBodyLength) codes.Add("body_too_long");
        if (codes.Count > 0) throw BalanceRequestException.Invalid([.. codes]);
        if (unsaved) content.SourceHash = BalanceUpdatesService.HashOf(content);

        var shown = post ?? new BalanceUpdatePost();
        shown.PublishedAt ??= time.GetUtcNow();
        var html = PostPage(service.Catalog, shown, content, lang, BalanceIcons.DataUri);
        var unknown = service.UnknownNames(content, MaxUnknownNames);
        // A preview must not spend the daily cap retrying what already failed; publish and "translate again" do.
        if (!unsaved) service.QueueTranslations(post!.Id, post.Revision, retryFailed: false);
        return new Preview(html, unknown, Select(content, lang).State);
    }

    /// <summary><c>?lang=</c>, then the client's language header, then Accept-Language, then English.</summary>
    public static string ResolveLanguage(HttpContext context)
    {
        if (Supported(context.Request.Query["lang"].ToString()) is { } asked) return asked;

        var client = context.Request.Headers[MasterLocalization.HeaderName].ToString();
        if (client.Length > 0 && Supported(MasterLocalization.Normalize(client)) is { } own) return own;

        return context.Request.GetTypedHeaders().AcceptLanguage
            .Where(value => value.Quality is not 0)
            .OrderByDescending(value => value.Quality ?? 1)
            .Select(value => Supported(value.Value.ToString()))
            .FirstOrDefault(value => value is not null) ?? "en";
    }

    private static string? Supported(string tag)
    {
        var primary = tag.Split('-', '_')[0].ToLowerInvariant();
        return Languages.ContainsKey(primary) ? primary : null;
    }

    public static bool HasPublished(BalanceUpdatesService service)
    {
        try
        {
            return Published(service).Count > 0;
        }
        catch (BalanceRequestException)
        {
            return false;
        }
    }

    private static bool IsPublic(BalanceUpdatePost post) =>
        post.Status == BalancePostStatuses.Published && post.Published is not null;

    private static List<BalanceUpdatePost> Published(BalanceUpdatesService service) =>
        service.List().Where(IsPublic).OrderByDescending(post => post.PublishedAt).ToList();

    /// <summary>
    /// The two tabs, as plain links. Styled inline so that they look the same on the balance pages and inside an
    /// operator's own announcements page, whatever its stylesheet says.
    /// </summary>
    public static string Tabs(string language, bool balance)
    {
        var ui = Languages[language];
        string Tab(string path, string label, bool current) =>
            $"<a href=\"{path}?lang={language}\"{(current ? " aria-current=\"page\"" : "")} style=\"all:initial;flex:1;" +
            "box-sizing:border-box;cursor:pointer;text-align:center;padding:11px 8px;font:900 13px/1.3 system-ui,-apple-system," +
            "'Segoe UI',Roboto,sans-serif;letter-spacing:.08em;text-transform:uppercase;" +
            (current ? "background:#171719;color:#ffe243" : "background:#fffdf6;color:#171719") +
            $"\">{Encode(label)}</a>";
        return "<nav class=\"kf-tabs\" style=\"all:initial;display:flex;box-sizing:border-box;width:min(820px,calc(100% - 32px));" +
               "margin:18px auto 0;border:3px solid #171719;box-shadow:4px 4px 0 #171719\">" +
               Tab(AnnouncementsPath, ui.Announcements, !balance) + Tab(ListPath, ui.Title, balance) + "</nav>";
    }

    /// <summary>
    /// An operator's HTML announcements with the tabs added and nothing else touched: right under the page's header,
    /// where the balance pages have them. A page without a header only gets a floating bar, and only once there is a
    /// balance post to go to.
    /// </summary>
    public static string WithTabs(string html, string language, Func<bool> hasBalancePosts)
    {
        const string headerEnd = "</header>";
        var header = html.IndexOf(headerEnd, StringComparison.OrdinalIgnoreCase);
        if (header >= 0) return html.Insert(header + headerEnd.Length, Tabs(language, balance: false));
        return hasBalancePosts() ? html + FloatingTabs(language) : html;
    }

    /// <summary>
    /// A small bar fixed to the bottom, styled inline so that the page's own rules matter as little as possible.
    /// </summary>
    private static string FloatingTabs(string language)
    {
        var ui = Languages[language];
        const string link = "all:initial;display:inline-block;padding:9px 14px;font:700 14px/1.2 system-ui,sans-serif;" +
                            "cursor:pointer;white-space:nowrap;";
        return "\n<div style=\"all:initial;display:block;height:64px\"></div>" +
               "<nav style=\"all:initial;position:fixed;left:50%;bottom:10px;transform:translateX(-50%);z-index:2147483647;" +
               "display:flex;max-width:96vw;background:#fffdf6;border:3px solid #171719;box-shadow:4px 4px 0 #171719\">" +
               $"<a href=\"{AnnouncementsPath}?lang={language}\" aria-current=\"page\" style=\"{link}background:#ffe243;color:#171719\">" +
               Encode(ui.Announcements) + "</a>" +
               $"<a href=\"{ListPath}?lang={language}\" style=\"{link}color:#171719\">" + Encode(ui.Title) + "</a></nav>";
    }

    /// <summary>Shown instead of a redirect to external announcements, once there is something in the other tab.</summary>
    public static string ExternalAnnouncementsPage(string language, string url)
    {
        var ui = Languages[language];
        var main = $"<h1>{Encode(ui.Announcements)}</h1><p class=\"patch\"><a class=\"go\" href=\"{Encode(url)}\" rel=\"noopener noreferrer\">" +
                   $"{Encode(ui.Announcements)} →</a></p>";
        return Document(language, ui.Announcements, Tabs(language, balance: false), main);
    }

    private static string ListPage(
        NameCatalog catalog, IReadOnlyList<BalanceUpdatePost> posts, string language,
        Func<CatalogEntity, string?> icons)
    {
        var ui = Languages[language];
        var main = new StringBuilder().Append("<h1>").Append(Encode(ui.Title)).Append("</h1>")
            .Append(Selector(language, ListPath));
        if (posts.Count == 0) main.Append("<p class=\"patch\">").Append(Encode(ui.Empty)).Append("</p>");
        foreach (var post in posts) main.Append(Article(catalog, post, post.Published!, language, icons));
        return Document(language, ui.Title, Tabs(language, balance: true), main.ToString());
    }

    private static string PostPage(
        NameCatalog catalog, BalanceUpdatePost post, BalanceContent content, string language,
        Func<CatalogEntity, string?> icons)
    {
        var ui = Languages[language];
        var path = post.Id.Length == 0 ? ListPath : ListPath + "/" + post.Id;
        var main = $"<h1>{Encode(ui.Title)}</h1>" +
                   $"<p class=\"back\"><a href=\"{ListPath}?lang={language}\">← {Encode(ui.All)}</a></p>" +
                   Selector(language, path) + Article(catalog, post, content, language, icons);
        return Document(language, PlainText(catalog, Select(content, language).Title, language), Tabs(language, balance: true), main);
    }

    private static string MessagePage(string language, string message)
    {
        var ui = Languages[language];
        var main = $"<h1>{Encode(ui.Title)}</h1><p class=\"patch\">{Encode(message)}</p>" +
                   $"<p class=\"back\"><a href=\"{ListPath}?lang={language}\">← {Encode(ui.All)}</a></p>";
        return Document(language, ui.Title, Tabs(language, balance: true), main);
    }

    private static string Article(
        NameCatalog catalog, BalanceUpdatePost post, BalanceContent content, string language,
        Func<CatalogEntity, string?> icons)
    {
        var ui = Languages[language];
        var text = Select(content, language);
        var markup = new BalanceMarkup(catalog, language, icons);
        var textLanguage = text.Language == language ? "" : $" lang=\"{Encode(text.Language)}\"";
        var title = markup.Inline(text.Title, links: false);
        var output = new StringBuilder("<article class=\"patch\"><div class=\"patch-head\">")
            .Append("<h2 class=\"title\"").Append(textLanguage).Append('>');
        if (post.Id.Length > 0) output.Append("<a href=\"").Append(ListPath).Append('/').Append(post.Id)
            .Append("?lang=").Append(language).Append("\">").Append(title).Append("</a>");
        else output.Append(title);
        output.Append("</h2><p class=\"meta\">");
        if (post.PublishedAt is { } published) output.Append(Time(published));
        if (post.RepublishedAt is { } republished)
        {
            output.Append(" · ").Append(string.Format(Encode(ui.Updated), Time(republished)));
        }

        output.Append("</p></div>");
        if (text.Fallback) output.Append("<p class=\"notice\">").Append(Encode(ui.Original)).Append("</p>");
        return output.Append("<div class=\"body\"").Append(textLanguage).Append('>').Append(markup.Render(text.Body))
            .Append("</div></article>").ToString();
    }

    private static Selected Select(BalanceContent content, string language)
    {
        Selected Original(string state) => new(content.Title, content.Body, content.SourceLang, state);

        if (language == content.SourceLang) return Original("source");
        if (!content.Translations.TryGetValue(language, out var translation)) return Original("missing");
        // An empty hash is a language never translated yet (pending or failed), not a stale translation.
        if (translation.SourceHash != content.SourceHash && translation.SourceHash.Length > 0)
        {
            return Original(TranslationStates.Outdated);
        }

        if (translation.State != TranslationStates.Ready) return Original(translation.State);
        return string.IsNullOrWhiteSpace(translation.Body)
            ? Original("missing")
            : new Selected(translation.Title, translation.Body, language, TranslationStates.Ready);
    }

    private static string Selector(string current, string path) =>
        $"<nav class=\"langs\" aria-label=\"{Encode(Languages[current].Language)}\">" + string.Concat(Languages.Select(entry =>
            $"<a href=\"{path}?lang={entry.Key}\" lang=\"{entry.Key}\" hreflang=\"{entry.Key}\"" +
            $"{(entry.Key == current ? " aria-current=\"true\"" : "")}>{entry.Value.Name}</a>")) + "</nav>";

    // As the announcements page writes them: ISO dates, here in UTC.
    private static string Time(DateTimeOffset time)
    {
        var date = time.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return $"<time datetime=\"{date}\">{date}</time>";
    }

    /// <summary>For the document title, where there is no markup.</summary>
    private static string PlainText(NameCatalog catalog, string title, string language)
    {
        var html = new BalanceMarkup(catalog, language, _ => null).Inline(title, links: false);
        var text = new StringBuilder();
        var inTag = false;
        // Every '<' in the rendered output opens one of our own tags: the author's are encoded.
        foreach (var c in html)
        {
            if (c == '<') inTag = true;
            else if (c == '>') inTag = false;
            else if (!inTag) text.Append(c);
        }

        return WebUtility.HtmlDecode(text.ToString());
    }

    private static IResult Html(HttpContext context, string html, int status = StatusCodes.Status200OK)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["Content-Security-Policy"] = ContentSecurityPolicy;
        return Results.Content(html, "text/html; charset=utf-8", statusCode: status);
    }

    private static string Document(string language, string title, string tabs, string main) =>
        $"<!doctype html><html lang=\"{language}\"><head><meta charset=\"utf-8\">" +
        "<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">" +
        "<meta name=\"theme-color\" content=\"#ffe243\">" +
        $"<title>{Encode(title)}</title><style>{Style}</style></head><body>" +
        "<header class=\"topbar\"><div class=\"wrap topbar-inner\">" +
        $"<a class=\"brand\" href=\"{Site}/\" aria-label=\"Fenix home\"><img src=\"{Site}/assets/fenix-f.png\" alt=\"Fenix\"></a>" +
        $"<a class=\"home-link\" href=\"{Site}/\">{Encode(Languages[language].Download)}</a></div></header>" +
        $"{tabs}<main class=\"wrap\">{main}</main></body></html>";

    private static string Encode(string text) => WebUtility.HtmlEncode(text);

    // The published announcements page (docs/updates-page.html): its header, width, type and cards. The disc and
    // kicker cards and the section marks use only its yellow, black and white.
    private const string Style =
        ":root{color-scheme:light;--yellow:#ffe243;--black:#171719;--white:#fffdf6}*{box-sizing:border-box}" +
        "html{overflow-y:scroll}" +
        "body{min-width:320px;margin:0;color:var(--black);background:var(--yellow);overflow-wrap:anywhere;" +
        "font-family:system-ui,-apple-system,\"Segoe UI\",Roboto,sans-serif;line-height:1.5}" +
        "a{color:inherit;text-underline-offset:2px}" +
        ".wrap{width:min(820px,calc(100% - 32px));margin-inline:auto}" +
        ".topbar{background-color:var(--yellow);background-image:repeating-linear-gradient(135deg,rgba(23,23,25,.10) 0 2px," +
        "transparent 2px 11px);border-bottom:4px solid var(--black)}" +
        ".topbar-inner{min-height:72px;display:flex;align-items:center;justify-content:space-between;gap:12px}" +
        ".brand{display:inline-flex;padding:7px 10px;background:var(--black)}" +
        ".brand img{display:block;height:clamp(46px,7vw,62px);width:auto}" +
        ".home-link{font-weight:900;font-size:.82rem;letter-spacing:.08em;text-transform:uppercase}" +
        "h1,.title,.name,.body h3,.body h4{font-family:Impact,Haettenschweiler,\"Arial Narrow Bold\",sans-serif;font-style:italic}" +
        "h1{margin:30px 0 22px;font-size:clamp(2.2rem,8vw,3.6rem);line-height:.95;text-transform:uppercase}" +
        ":lang(ja) h1,:lang(zh) h1,.title:lang(ja),.title:lang(zh),.name:lang(ja),.name:lang(zh){font-style:normal}" +
        ".patch{margin:0 0 26px;padding:clamp(16px,4vw,26px);background:var(--white);border:3px solid var(--black);" +
        "box-shadow:6px 6px 0 var(--black)}" +
        ".patch-head{display:flex;flex-wrap:wrap;align-items:baseline;justify-content:space-between;gap:4px 14px}" +
        ".title{margin:0;font-size:clamp(1.5rem,5vw,2rem);text-transform:uppercase}.title a{text-decoration:none}" +
        ".meta{margin:0;font-size:.82rem;font-weight:800}" +
        ".langs{display:flex;flex-wrap:wrap;gap:6px;margin:0 0 20px}" +
        ".langs a{padding:4px 8px;font-size:.82rem;font-weight:800;text-decoration:none;border:2px solid var(--black);" +
        "background:var(--white)}" +
        ".langs a[aria-current]{background:var(--black);color:var(--white)}" +
        ".back{margin:0 0 12px;font-weight:900;font-size:.82rem;letter-spacing:.08em;text-transform:uppercase}" +
        ".notice{background:var(--yellow);border-left:6px solid var(--black);padding:8px 12px;font-size:.9rem;font-weight:600}" +
        ".body h3{font-size:1.5rem;margin:24px 0 8px;text-transform:uppercase}" +
        ".body h4{font-size:1.3rem;margin:22px 0 8px;text-transform:uppercase;border-bottom:3px solid var(--black)}" +
        // The announcements page's own section label.
        ".body h5{display:table;margin:18px 0 6px;padding:3px 10px;color:var(--white);background:var(--black);" +
        "font-size:.78rem;letter-spacing:.1em;text-transform:uppercase}" +
        ".body ul,.body ol{padding-left:1.2em;margin:8px 0}.body li{margin:3px 0}" +
        "blockquote{margin:12px 0;padding:2px 12px;border-left:4px solid var(--black)}" +
        "code{background:rgba(23,23,25,.08);padding:1px 5px;font-size:.92em}" +
        ".chip{display:inline-flex;align-items:center;gap:6px;vertical-align:middle;max-width:100%;padding:1px 8px 1px 2px;" +
        "background:var(--yellow);border:2px solid var(--black);font-weight:800;line-height:1.3}" +
        ".chip>span:only-child{padding-left:6px}.chip img{height:26px;width:auto;flex:none}" +
        ".title .chip{display:inline;padding:0;background:none;border:0}.title .chip>span{padding:0}" +
        ".title .chip img{height:1.1em;vertical-align:-.15em;margin-right:4px}" +
        // Generated sections: a shape and a treatment of the palette, next to the heading's own words.
        ".buff{--fill:var(--yellow);--ink:var(--black);--mark:\"\\25B2\"}" +
        ".nerf{--fill:var(--black);--ink:var(--yellow);--mark:\"\\25BC\"}" +
        ".adjust{--fill:var(--white);--ink:var(--black);--mark:\"\\25C6\"}" +
        ".body h5.sec{color:var(--ink);background:var(--fill);border:2px solid var(--black);font-size:.95rem;padding:4px 12px}" +
        ".sec::before{content:var(--mark) / \"\";margin-right:8px}" +
        // Cards, one per disc or kicker.
        ".body .cards{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));align-items:start;gap:16px;" +
        "list-style:none;padding:0;margin:12px 0 18px}" +
        ".body .item{position:relative;margin:0;background:var(--white);border:3px solid var(--black);box-shadow:4px 4px 0 var(--black)}" +
        ".head{display:flex;align-items:center;gap:12px;padding:10px 36px 10px 10px}" +
        ".art{flex:none;display:flex;align-items:center;justify-content:center;width:88px;height:88px;" +
        "background-color:var(--yellow);border:3px solid var(--black)}" +
        ".art img{width:100%;height:100%;object-fit:contain}.art img.kicker{object-fit:cover}" +
        ".name{min-width:0;font-size:1.3rem;font-weight:900;line-height:1.15;letter-spacing:.02em;text-transform:uppercase}" +
        ".cards.buff .item::after,.cards.nerf .item::after,.cards.adjust .item::after{content:var(--mark) / \"\";position:absolute;" +
        "top:0;right:0;width:28px;height:28px;line-height:24px;text-align:center;font-size:.85rem;color:var(--ink);" +
        "background:var(--fill);border-left:3px solid var(--black);border-bottom:3px solid var(--black)}" +
        // Kickers: the portrait on a black band.
        ".item.kicker .head{background:var(--black);color:var(--white)}.item.kicker .art{border-color:var(--yellow)}" +
        ".item.kicker::after{border-color:var(--white)!important}" +
        ".body .rows{list-style:none;margin:0;padding:0;border-top:3px solid var(--black)}" +
        ".body .rows>li{margin:0;padding:7px 12px}" +
        ".kv{display:flex;flex-wrap:wrap;align-items:baseline;justify-content:space-between;gap:2px 12px}" +
        ".rows>li+li{border-top:1px solid rgba(23,23,25,.18)}" +
        ".label{font-size:.9rem;font-weight:600}.label::first-letter{text-transform:uppercase}" +
        ".chg{white-space:nowrap}.old{color:#5f5f66}.arr{font-weight:900;padding:0 1px}" +
        ".new{background:var(--yellow);padding:0 5px;font-weight:900}" +
        ".rows .chg{margin-left:auto;font-variant-numeric:tabular-nums}.rows .new{font-size:1.1rem}" +
                ".go{font-weight:900;font-size:1.1rem}" +
        "@media (max-width:640px){.body .cards{grid-template-columns:minmax(0,1fr)}.art{width:64px;height:64px}" +
        ".name{font-size:1.15rem}}" +
        "@media (prefers-reduced-motion:no-preference){.item{animation:rise .35s ease-out both}" +
        "@keyframes rise{from{opacity:0;transform:translateY(8px)}}}";
}
