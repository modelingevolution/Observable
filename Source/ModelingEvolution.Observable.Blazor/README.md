# Minimal MVVM for Blazor
- Observable
- ObservableForEach
## ObservableForEach: virtualized mode (`Mode`)

For a long list (hundreds to thousands of rows) render only the rows near the scroll viewport:

```razor
<div style="height: 600px; overflow-y: auto">
    <ObservableForEach ItemSource="@Vm.Blocks" Mode="ObservableForEachMode.Virtualized"
                       IsNotifyPropertyChangedEnabled="true">
        <BlockRow Model="@context" />
    </ObservableForEach>
</div>
```

- `Mode="ObservableForEachMode.All"` (the default) renders every item, exactly as before.
- `Virtualized` uses this library's own list (`VirtualizedList`, with its script `virtualization.js`).
  Each row is wrapped as in `All` (`Observable` per item, keyed by `Key` or `Id`), so an item's property
  change redraws only that row.
- The list needs a scroll container: an ancestor with a fixed height and `overflow-y: auto` (or the page).
  The item type must be an `IVirtualItem` (it knows its height): the rows not drawn are laid out by the exact sum of their heights.
- The browser holds the rows' heights, works out which rows are near the viewport and asks for them. A change of the source is told to it as
  what it is (at this row, so many go, these heights come), after the rows are drawn. All the changes one gesture makes are drawn once.
  Tested with 3000 mixed changes from another thread during scrolling: no exception, and the right rows once the changes stop.
- `Filter` is not supported here (`NotSupportedException`): give the list a filtered collection (`ObservableCollectionView`).
- `EmptyContent` behaves as in `All` (shown when the source has no items).
- Set `FollowEnd="true"` to bring an appended row into view when any part of the previous last row was visible.
  Scrolling away pauses following, even if overscan still renders that row. The default is off.
- The list renders the rows in the viewport and `OverscanCount` rows beyond it on each side (default 3); before the browser has asked, the first
  100 rows and twice the overscan. Measure the overscan for your list.

## Identity: rows are keyed by `Id`

When the item type has a public property named `Id`, the rows are keyed by it; no `Key` is needed:

```razor
<ObservableForEach ItemSource="@Vm.Blocks" IsNotifyPropertyChangedEnabled="true">
    <BlockRow Model="@context" />
</ObservableForEach>
```

- The `Id` may be of any type (a `string`, a `Guid`, a `record struct` id). When a type hides an
  inherited `Id` with `new`, the most-derived one is used. An interface or base class declaring `Id`
  works when it is the list's item type.
- An explicit `Key` wins over `Id`. An item type without `Id` and no `Key` renders unkeyed, as before.
- A `null` `Id` leaves that row unkeyed. Two rows with equal `Id`s throw, as duplicate keys do
  (see [Duplicate keys](#duplicate-keys-an-error-naming-a-type-you-never-wrote)).
- **Behaviour change in this version:** lists of items with an `Id` are keyed, without any change to
  their markup; the same object read twice in one render (a concurrent insert or remove) is drawn
  once; two different items with the same `Id` throw.

## ObservableForEach: keeping item identity (`Key`)

Without a key (no `Key`, and an item type with no `Id`) `ObservableForEach` renders its loop body unkeyed, so Blazor matches items by
**position**. If the collection slides — items dropped at the front, appended at the back — every
surviving item lands at a new index and its subtree is re-hosted onto a different item. In a browser
that tears down and rebuilds the whole list: a text selection inside a surviving row is lost and
keyboard focus drops to the document body.

Key the items to match them by **identity** instead, by their `Id` (above) or by `Key`:

```razor
<ObservableForEach ItemSource="@Vm.Messages" Key="@(m => m.Id)" IsNotifyPropertyChangedEnabled="true">
    <MessageCard Model="@context" />
</ObservableForEach>
```

- Survivors keep their component instance and DOM nodes across inserts, removals, moves, a snapshot
  swap and a filter change; only items that actually entered or left are created or disposed.
- The keys **must be unique among the rendered items** (after `Filter`) — see
  [Duplicate keys](#duplicate-keys-an-error-naming-a-type-you-never-wrote) below.
- Leaving `Key` unset keys the rows by `Id` when the item type has one; otherwise rendering is
  exactly as before.
- Cost: see [What keying costs](#what-keying-costs) — free in the notify branch, not free in the
  plain one.
- A `@key` written **inside** the child content does not work: an invoked `RenderFragment<TItem>` is
  emitted inside a render-tree region, and Blazor only matches keys among direct siblings, so such a
  key never matches across a positional shift. The key has to be applied by `ObservableForEach`.

### Duplicate keys: an error naming a type you never wrote

If two rendered items produce the same key, Blazor throws `InvalidOperationException`, and the
message names a component from **this library** rather than anything in your code:

```
More than one sibling of component 'ModelingEvolution.Observable.Blazor.KeyedItem'
has the same key value, 'dup'. Key values must be unique.
```

```
More than one sibling of component
'ModelingEvolution.Observable.Blazor.Observable`1[YourApp.RowVm]'
has the same key value, 'dup'. Key values must be unique.
```

(The first is the plain branch, the second the `IsNotifyPropertyChangedEnabled` branch.) **It is not
a bug in the library.** It means two items in *your* `ItemSource` returned equal values from your
`Key`, and the quoted key value tells you which. It fails fast in both modes (`All` and
`Virtualized`).

The same object read twice in one render — the list is walked by index while another thread inserts
or removes — is drawn once and does not throw. Value-type items have no identity of their own to tell
such a repeat from a second equal item, so a keyed list of value-type items is walked as before and
can throw there.

Picking a key for rows that are records or structs: `record` types have **value** equality, so
`Key="@(r => r)"` — or any key built only from the displayed fields — makes two rows that happen to
hold the same data collide, and a screen that renders fine today starts throwing. Key on something
guaranteed unique per row instead:

```razor
@* good: a real identity *@
<ObservableForEach ItemSource="@Vm.Invoices" Key="@(i => i.InvoiceId)"> ... </ObservableForEach>

@* also fine: a composite that is unique by construction *@
<ObservableForEach ItemSource="@Vm.Lines" Key="@(l => (l.DocumentId, l.LineNo))"> ... </ObservableForEach>

@* bad: two lines with the same amount now collide *@
<ObservableForEach ItemSource="@Vm.Lines" Key="@(l => l.Amount)"> ... </ObservableForEach>
```

If your rows genuinely have no unique identity, leave `Key` unset and give the item type no `Id` —
unkeyed rendering never throws. An item type whose `Id` is not unique in the list needs a `Key` that is.

### Do not refresh by clearing in place

This is the commonest refresh idiom, and `Key` does nothing for it:

```csharp
_items.Clear();                       // raises Reset -> renders an EMPTY list, disposes every row
foreach (var x in fresh) _items.Add(x);   // rows are rebuilt from scratch
```

`ObservableCollection.Clear()` raises `Reset` by itself. The component re-renders at that moment with
an empty list and disposes every row; only then do the re-added items arrive. No key can preserve a
row across a render in which the row was not present — so a screen that adopts `Key` while clearing
in place gets no benefit and no error telling it why.

Either assign a new collection:

```csharp
var next = new ObservableCollection<RowVm>();
foreach (var x in fresh) next.Add(x);
Items = next;              // ItemSource changes once; rows present in both keep their identity
```

or mutate the existing collection in place (add, remove, move the individual rows that changed) so no
`Reset` is raised at all. Both are covered by tests in this repo.

### What keying costs

**With no key (no `Key`, no `Id`) you pay nothing.** No `KeyedItem` is ever constructed, in either branch.

**In the notify branch (`IsNotifyPropertyChangedEnabled="true"`) keying is free.** The key goes on
the `<Observable>` wrapper the component already renders, so no component is added.

**In the plain branch it is not free.** Keying adds one `KeyedItem` per row, and at a thousand rows
that is visible on first render:

| 1000 rows, first render, plain branch | time | allocations |
|---|---|---|
| unkeyed | 15 ms | 3,362 KB |
| keyed | 46 ms | 5,864 KB |

Roughly 3× the time and 1.7× the allocations on first render. The wrapper costs about **64 bytes per
row per render**; in the notify branch it costs nothing, because no component is added there.

**What it buys is DOM identity, not fewer bytes.** An earlier version of this section claimed keying
"buys the opposite on every update". Measured, that is not true of allocation: sliding a 1000-row
window by 40 allocates 1.06× unkeyed in the notify branch and 0.91× in the plain one — a wash either
way. The real return is that surviving rows keep their DOM nodes, so a text selection and keyboard
focus survive the update. That is measurable in a browser and not in these tests. Key for that
reason, not for allocation.

So keying pays for lists that **change under the user** — a feed, a sliding window, a grid they
filter and sort while reading it — and is not worth it for a large table that renders once and sits
still.

### Value-type keys box — prefer a reference key

`Key` is `Func<TItem, object?>`, so returning an `int`, a `Guid` or a tuple **boxes once per row per
render**. Measured at 1000 rows:

| key | extra allocation per render | per row |
|---|---|---|
| `m => m.Id` (string) | 0 | 0 B |
| `m => m.Seq` (int) | +24 KB | 24 B |
| `m => (m.A, m.B)` (tuple) | +24 KB | 24 B |
| `m => $"{m.A}-{m.B}"` (composed string) | +48 to +88 KB | 48-88 B |

Practical guidance:

- **Prefer a key that is already a reference** — a `string` id, or the item itself when it has
  identity. It allocates nothing.
- **A value-type key is fine for ordinary lists.** 24 B/row is ~8-11% of a 1000-row re-render. At a
  few hundred rows it is noise; at thousands of rows re-rendering often, it is worth removing.
- **The composite-tuple advice above still stands** — a `(int, int)` tuple boxes into the same 24
  bytes a plain `int` does, so a composite key costs no more than a simple one.
- **Do not compose a string to dodge the box.** It allocates a fresh string per row per render — 2×
  to 3.7× the cost of the box it was meant to avoid. Accept the box, or key on something that is
  already a reference.

All of these numbers are one measurement, on one machine, under bUnit rather than a browser, and
they are pinned by tests in this repo (`ObservableForEachKeyAllocationTests`) so the guidance cannot
drift from the code. Treat them as the shape of the trade-off, not a guarantee; if it matters at
your row counts, measure your own screen.

## Virtualized mode (2.0.0)

`ObservableForEach` with `Mode = ObservableForEachMode.Virtualized` is our own virtualized list (copied from ASP.NET Core's `Virtualize`, v10.0.16, and changed): it draws only the window around the viewport, lays out the rest by the exact sum of the items' heights, and `ScrollToIndexAsync(index, ScrollAlign.Nearest | Center)` brings an item into the page and into view.

- **An item needs its height:** the item type implements `IVirtualItem` (`double Height`, in CSS pixels). The mode is a run-time parameter, so the type system cannot require it; a type that does not implement it is refused at the first render with a `NotSupportedException` ("cannot place an item whose height it does not know").
- **No `Filter` in this mode:** it is refused with a `NotSupportedException`. Give it the filtered list.
- **A height changed in place is not followed:** the sums are computed again on a collection change or a new list. Raise a collection change, or give a new list (a stack gives a new list when a group folds).

## Reading a live conversation

The sample at `/conversation` keeps a conversation in memory. Choose **Middle**, then **Add reply**.
The new reply is counted while you read. Choose **Latest** to see it. **Last loaded message**
moves to a held key. The jobs example at `/live-query` shows the entire result of a smaller query.

Give `LiveList` a parent with a height, the window and a template. The list uses the stored row key
from the window to keep the reader’s place. It disposes the window when it leaves the page.

```razor
<div style="height:60vh">
    <LiveList Window="_window" PrefetchDistance="2000"
              Context="message" @ref="_list">
        <p>@message.Text</p>
    </LiveList>
</div>

@code {
    private readonly ConversationHistory _history = new();
    private LiveWindow<int, Message, MessageView> _window = default!;
    private LiveList<int, Message, MessageView> _list = default!;

    protected override Task OnInitializedAsync()
    {
        _window = new(_history.Feed, _ => new MessageView(), pageSize: 48);
        return _window.ShowEndAsync(_history);
    }

    private Task FindAsync(int key) => _list.ScrollToAsync(key);
}
```

`pageSize` counts rows in a database page. `PrefetchDistance` measures pixels above and below the
viewport and defaults to 2000. Rows may have different heights. The script keeps the end visible
while the reader is there. Elsewhere it remembers the middle row and its position while rows load,
leave or change size. `ScrollToAsync(key)` brings a held row into view. To visit an unloaded row,
call `ShowAroundAsync` on the window with the query and the stored row.

The list loads its script from the library's static assets on the first interactive render.
If a live update fails, the error replaces the messages.
