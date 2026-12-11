using Base.Core;
using Base.Service;
using Todo.Data;
using Todo.Logic;

namespace Todo.Services;

/// <summary>The Eingang: its count and the newest <see cref="Inbox.MaxRows"/> rows, plus the numbers the menu shows (two statements in one batch).</summary>
public sealed record InboxView(ItemRow[] Rows, int Total);

[NoTool("the inbox is a page's part")]
public sealed class ReadInbox : Service<None, InboxView>
{
    public override ServiceInfo Info => new(Op.Read, "items.read");

    protected override async ValueTask<Result<InboxView>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var rows = batch.Add($"""
            select {ItemSql.Columns} from item i {ItemSql.CallerJoins}
            where {Visible.Item} and {ItemSql.InboxWhere}
            order by i.created_at desc, i.id desc limit $2
            """, ItemSql.Read, c.UserId, Inbox.MaxRows);
        var total = batch.Add($"select count(*)::int from item i where {Visible.Item} and {ItemSql.InboxWhere}", r => r.GetInt32(0), c.UserId);
        await batch.RunAsync(c.Ct);
        return new InboxView([.. rows.Items.Where(Inbox.Matches)], total.Items.Count > 0 ? total.Items[0] : 0);
    }
}
