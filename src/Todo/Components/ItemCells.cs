using Base.Ui;
using Todo.Data;

namespace Todo.Components;

/// <summary>What the list All, its panel and the item's page write alike: the kind in words, how it comes back or how far it is, who it is for. Written straight into the buffer, like the base's tables.</summary>
internal static class ItemCells
{
    public static string KindKey(ItemRow i) => i.Kind switch { "list" => "kind.list", "project" => "kind.project", "chore" => "kind.chore", _ => "kind.task" };

    public static string KindIcon(ItemRow i) => i.Kind switch { "list" => Ic.List, "project" => Ic.Folder, "chore" => Ic.Refresh, _ => Ic.CheckCircle };

    /// <summary>The kind as a tag with its symbol and its word (UI rule C2: a word, never a symbol alone).</summary>
    public static void KindBadge(ref Html h, ItemRow i)
    {
        h.Open(Tag.Span); h.Class("badge"u8); h.Class("no"u8); h.Class("fixed"u8);
        Icon.Write(ref h, KindIcon(i));
        h.T(KindKey(i));
        h.Close(Tag.Span);
    }

    /// <summary>How a chore comes back ("every 7 days", "turn by turn, every 2 days"), how far a checklist is ("4 of 9") or a project ("step 2 of 7"); a task has none.</summary>
    public static void Progress(ref Html h, ItemRow i)
    {
        switch (i.Kind)
        {
            case "list" when i.LinesTotal > 0: h.T("kind.n_of", [("n", i.LinesDone), ("of", i.LinesTotal)]); break;
            case "project" when i.LinesTotal > 0: h.T("kind.step_of", [("n", Math.Min(i.LinesDone + 1, i.LinesTotal)), ("of", i.LinesTotal)]); break;
            case "chore":
                if (i.Rotates) { h.T("today.rotates"); h.Text(", "); }
                Bits.Rule(ref h, i.Rule);
                break;
            default: h.Text("–"); break;
        }
    }

    /// <summary>Who it is for: a round mark with the initial and the name, else "Household" or "Private" in words.</summary>
    public static void Who(ref Html h, ItemRow i)
    {
        h.Open(Tag.Span); h.Class("who"u8);
        if (i.AssigneeName is { } name) { new Avatar(name).Write(ref h); h.Open(Tag.Span); h.Text(name); h.Close(Tag.Span); }
        else h.T(Bits.Whose(i.Household));
        h.Close(Tag.Span);
    }
}
