using ChoirLauncher.Core;
using Xunit;

namespace ChoirLauncher.Core.Tests;

public sealed class PriorityEditingTests
{
    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("6")]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("2.5")]
    [InlineData("word")]
    [InlineData("999999999999")]
    public void InvalidPriorityIsRejected(string input) =>
        Assert.False(ModPriorityOrder.TryParsePosition(input, 5, out _));

    [Fact]
    public void DirectMovesUseFullProfileAndRoundTripThroughHistoryAndStorage()
    {
        var original = Profile(5);
        var editor = new ProfileEditorSession(original);
        Assert.True(ModPriorityOrder.TryParsePosition(" 2 ", 5, out var target));
        Assert.True(editor.MoveToPosition("5", target));
        Assert.Equal(["1", "5", "2", "3", "4"], editor.Current.Mods.Select(x => x.EntryId));
        Assert.False(editor.Current.Mods.Single(x => x.EntryId == "2").Enabled);
        Assert.Equal(["5"], editor.CurrentSelection);
        Assert.False(editor.MoveToPosition("5", 1));
        Assert.Equal(1, editor.UndoCount);

        Assert.True(editor.MoveToPosition("2", 4));
        Assert.True(editor.MoveToPosition("4", 0));
        Assert.Equal(["4", "1", "5", "3", "2"], editor.Current.Mods.Select(x => x.EntryId));
        Assert.True(editor.Undo());
        Assert.Equal(["1", "5", "3", "4", "2"], editor.Current.Mods.Select(x => x.EntryId));
        Assert.True(editor.Redo());

        var json = ManagerProfileRepository.Serialize(editor.Current);
        Assert.Equal(editor.Current.Mods, ManagerProfileRepository.Deserialize(json).Mods);
    }

    [Fact]
    public void DragAcrossFiveHundredRowsUsesRecalculatedTargetAndKeepsHiddenRowsInOrder()
    {
        var editor = new ProfileEditorSession(Profile(500));
        Assert.True(ModListDragGeometry.ScrollDelta(2, 400) < ModListDragGeometry.ScrollDelta(40, 400));
        Assert.True(ModListDragGeometry.ScrollDelta(398, 400) > ModListDragGeometry.ScrollDelta(360, 400));
        Assert.Equal(0, ModListDragGeometry.ScrollDelta(200, 400));
        Assert.Equal(0, ModListDragGeometry.ScrollDelta(400, 400));
        Assert.Null(ModListDragGeometry.BeforeRow(382, 344, 34));
        Assert.True(ModListDragGeometry.BeforeRow(382, 378, 34));
        Assert.False(ModListDragGeometry.BeforeRow(382, 359, 34));
        Assert.True(editor.MoveAfter(["3"], "499"));
        Assert.Equal("3", editor.Current.Mods[498].EntryId);
        Assert.Equal(Enumerable.Range(1, 500).Where(i => i != 3).Select(i => i.ToString()),
            editor.Current.Mods.Select(x => x.EntryId).Where(id => id != "3"));
        Assert.True(editor.Undo());
        Assert.Equal("3", editor.Current.Mods[2].EntryId);
    }

    private static ManagerProfile Profile(int count)
    {
        var ids = Enumerable.Range(1, count).Select(x => x.ToString()).ToArray();
        var entries = ids.Select(id => new ManagerProfileEntry(id, id, ModSourceType.Local, id, null,
            int.Parse(id) % 2 == 1, null, null, null)).ToArray();
        var now = DateTimeOffset.UtcNow;
        return new(ManagerProfileValidator.CurrentSchemaVersion, "test-profile", "Test Profile", "0.71.44",
            entries, [], now, now, null, null);
    }
}
