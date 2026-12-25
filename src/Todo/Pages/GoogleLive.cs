using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Todo.Pages;
using Todo.Services;

namespace Todo.Google;

/// <summary>The two pieces of the Google page that change by themselves while a sync runs (<see cref="LiveRegion"/>): the connection and the lists.</summary>
internal static class GoogleLive
{
    public const string Stream = "/api/live/google", Connection = "google-conn", Lists = "google-lists", Address = GoogleProvider.ReturnPath + "/state";
    public static readonly string[] Regions = [Connection, Lists];

    public static string Topic(Guid user) => "google:" + user.ToString("D");
}

/// <summary>One of the two pieces again, when the sync says it is through.</summary>
[Part(GoogleLive.Address, "items.read")]
public sealed class GoogleStatePart(ReadGoogleCard read, ReadOutsideWay readWay) : Part
{
    private IComponent _piece = new Text("");

    public override async ValueTask Load(PageContext c)
    {
        if (await c.Run(read, new None()) is not { Ok: true } card) return;
        var way = await c.Run(readWay, new OutsideProviderInput(GoogleProvider.Name));
        _piece = c.Query("piece") == GoogleLive.Lists ? new ListsBody(card.Value, FormState.Empty) : new ConnectedLine(card.Value, way.Ok ? way.Value : null);
    }

    public override IComponent Define() => _piece;
}
