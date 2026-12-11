using Base.Ui;

namespace Todo.Components;

/// <summary>
/// Links <c>p/TickInPlace.js</c>: with script, a tick (and the undo of a tick) posts in the background and puts the new rows in where they stand, so the page does not reload or jump. Without script nothing changes: the form
/// posts and leads back to the row (PAGE-01). Writes no markup.
/// </summary>
// stopgap for base: a form that posts in the background and swaps named parts of the page from the answer (the base has Deferred, LiveRegion and the table's panel, but no "post a form, swap parts"); see TickInPlace.js
internal sealed class TickInPlace : IComponent
{
    public void Write(ref Html h) => h.Use("p/TickInPlace.js");
}
