using Base.Ui;

namespace Todo.Pages;

/// <summary>
/// What Todo does with a person's Google account, in plain words. Public: no sign-in is needed to read it, because the person who is asked to allow access (and Google's review of the app) must be able to see it first. It names no person,
/// no address and no host: Todo is run by "the operator of this Todo", whoever that is, and the questions go to them.
/// </summary>
[Page("/privacy", PageAttribute.Public)]
public sealed class PrivacyPage : Page
{
    private bool _signedIn;

    public override ValueTask Load(PageContext c)
    {
        _signedIn = c.Caller is not null;
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page)
    {
        // a visitor without a session has no menu: the name of the app stands above the heading, as in the mockup (a signed-in person has the shell around the page)
        page.Title("privacy.title").Layout("narrow stack").WithoutHead();
        if (!_signedIn) page.Add(new Brand());
        page.Add(new PageHead("privacy.title", null, "privacy.sub", null, null, []));
        page.Add(new Card("privacy.who", new El(Tag.P, new T("privacy.who_text"))));
        page.Add(new Card("privacy.what", new El(Tag.P, new T("privacy.what_intro")), Bullets("privacy.what_1", "privacy.what_2", "privacy.what_3")));
        page.Add(new Card("privacy.kept", Bullets("privacy.kept_1", "privacy.kept_2", "privacy.kept_3")));
        page.Add(new Card("privacy.stop", Bullets("privacy.stop_1", "privacy.stop_2", "privacy.stop_3")));
        page.Add(new Card("privacy.questions", new El(Tag.P, new T("privacy.questions_text"))));
    }

    private static El Bullets(params string[] keys)
    {
        var items = new IComponent[keys.Length];
        for (var i = 0; i < keys.Length; i++) items[i] = new El(Tag.Li, new T(keys[i]));
        return new El(Tag.Ul, items).Class("stack");
    }

    /// <summary>The name and mark of the app at the top of a page that has no menu (a person who is not signed in sees none); a link to the start, which asks to sign in.</summary>
    private sealed class Brand : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Div); h.Class("page-head"u8);
            h.Open(Tag.A); h.Class("head-brand"u8); h.Set(Attr.Href, "/");
            h.Open(Tag.Span); h.Class("btile"u8); Icon.Write(ref h, Ic.Check); h.Close(Tag.Span);
            h.Open(Tag.B); h.T("privacy.app"); h.Close(Tag.B);
            h.Close(Tag.A);
            h.Close(Tag.Div);
        }
    }
}
