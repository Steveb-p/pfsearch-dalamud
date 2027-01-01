using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using PfSearch.Core.Model;
using PfSearch.Services;

namespace PfSearch.Windows;

/// <summary>The player's note on one friend and the groups they're in, opened from their badge in the game's Friend List. Closes once the note is saved.</summary>
internal sealed class FriendNoteWindow : Window
{
    private const float ContentWidth = 340;

    // About as tall as it gets with a few groups, to open it inside the screen.
    private const float UsualHeight = 320;

    private readonly Configuration config;
    private readonly ListImportSession import;
    private readonly ListEditor editor;

    private ListedCharacter? friend;
    private Vector2? moveTo;

    public FriendNoteWindow(Configuration config, ListImportSession import)
        : base("Friend###TenebrisFriendNote", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings)
    {
        this.config = config;
        this.import = import;
        this.editor = new ListEditor(import);
    }

    /// <summary>Opens it on the friend, at that place on the screen.</summary>
    public void Show(ListedCharacter character, Vector2 at)
    {
        this.friend = character;
        this.WindowName = $"{character.Name}###TenebrisFriendNote";
        this.editor.OpenNote(character);
        var viewport = ImGuiHelpers.MainViewport;
        var room = viewport.Pos + viewport.Size - (new Vector2(ContentWidth + 20, UsualHeight) * UiKit.Scale);
        this.moveTo = Vector2.Max(viewport.Pos, Vector2.Min(at, room));
        this.IsOpen = true;
        this.BringToFront();
    }

    public override void PreDraw()
    {
        if (this.moveTo is { } place)
        {
            ImGui.SetNextWindowPos(place);
            this.moveTo = null;
        }
    }

    public override void OnClose()
    {
        if (this.friend != null)
        {
            this.editor.CloseNote(this.friend);
        }
    }

    public override void Draw()
    {
        var status = this.import.Watch();
        this.editor.Update(status, this.config.GetConnection());
        var current = status.Lists?.Friends.FirstOrDefault(f => f.LodestoneId == this.friend?.LodestoneId);
        if (current == null || !this.editor.IsWritingNote(current))
        {
            this.IsOpen = false;
            return;
        }

        this.editor.DrawNote(current, ContentWidth * UiKit.Scale);
        UiKit.Section("Groups");
        this.editor.DrawGroupsOf(current, status);
    }
}
