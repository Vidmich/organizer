using Organizer.Core.Model;
using Organizer.Core.Storage;

namespace Organizer.Core.Tests;

/// <summary>Folders of notes lists: directories inside the list folder, notes as files in them.</summary>
public sealed class NoteFolderStoreTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 9, 11, 10, 15, 0, TimeSpan.Zero);

    private readonly TempDataFolder _tmp = new();
    private readonly TestTimeProvider _time = new(T0);
    private readonly FileOrganizerStore _store;

    public NoteFolderStoreTests()
    {
        _store = _tmp.NewStore(_time);
    }

    public void Dispose() => _tmp.Dispose();

    private async Task<ItemList> NewNotes()
    {
        var project = await _store.CreateProjectAsync("P");
        return await _store.CreateListAsync(project, "Notes", ListType.Notes);
    }

    // ---------------------------------------------------------------- loading

    [Fact]
    public async Task Load_reads_nested_folders_and_their_notes_with_ids_unique_per_list()
    {
        _tmp.WriteFile("P/Notes/_list.md", "---\ntype: notes\nnextId: 2\n---\n");
        _tmp.WriteFile("P/Notes/0001-top.md", "---\nid: 1\ntitle: Top\n---\n");
        _tmp.WriteFile("P/Notes/Recipes/_folder.md", "---\ncreated: 2026-01-02T00:00:00+00:00\n---\nThings to cook\n");
        _tmp.WriteFile("P/Notes/Recipes/0003-soup.md", "---\nid: 3\ntitle: Soup\n---\n");
        _tmp.WriteFile("P/Notes/Recipes/Sweet/0007-pancakes.md", "---\nid: 7\ntitle: Pancakes\n---\n");
        _tmp.WriteFile("P/Notes/Recipes/.drafts/0009-hidden.md", "---\nid: 9\ntitle: Hidden\n---\n");
        _tmp.WriteFile("P/Issues/_list.md", "---\ntype: issues\n---\n");
        _tmp.WriteFile("P/Issues/Sub/0004-nested.md", "---\nid: 4\ntitle: Nested\n---\n");

        var project = (await _store.LoadProjectAsync(_tmp.Sub("P")))!;
        var notes = project.Lists.Single(l => l.Name == "Notes");
        var issues = project.Lists.Single(l => l.Name == "Issues");

        notes.Items.Select(i => i.Id).Should().Equal(1, 3, 7);
        notes.NextId.Should().Be(8, "ids inside folders count");
        var recipes = notes.Folders.Should().ContainSingle().Subject;
        recipes.Name.Should().Be("Recipes");
        recipes.Parent.Should().BeNull();
        recipes.Path.Should().Be(_tmp.Sub("P", "Notes", "Recipes"));
        recipes.Description.Should().Be("Things to cook\n");
        recipes.Created.Should().Be(new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero));
        var sweet = recipes.Folders.Should().ContainSingle("dot-folders are ignored").Subject;
        sweet.Parent.Should().BeSameAs(recipes);
        sweet.Created.Should().Be(default, "no _folder.md");
        notes.Items.Single(i => i.Id == 1).Folder.Should().BeNull();
        notes.Items.Single(i => i.Id == 3).Folder.Should().BeSameAs(recipes);
        notes.Items.Single(i => i.Id == 7).Folder.Should().BeSameAs(sweet);
        notes.Items.Single(i => i.Id == 7).FilePath.Should().Be(_tmp.Sub("P", "Notes", "Recipes", "Sweet", "0007-pancakes.md"));

        issues.Folders.Should().BeEmpty("only notes lists have folders");
        issues.Items.Should().BeEmpty("files in sub-folders of other list types are not items");
    }

    // ---------------------------------------------------------------- folder operations

    [Fact]
    public async Task CreateFolder_writes_directory_and_metadata_and_sorts_by_name()
    {
        var notes = await NewNotes();

        var zeta = await _store.CreateFolderAsync(notes, null, "Zeta");
        var alpha = await _store.CreateFolderAsync(notes, null, "Alpha");
        var inner = await _store.CreateFolderAsync(notes, zeta, "Inner");

        notes.Folders.Should().Equal(alpha, zeta);
        zeta.Folders.Should().Equal(inner);
        inner.RelativePath.Should().Be("Zeta/Inner");
        inner.Path.Should().Be(_tmp.Sub("P", "Notes", "Zeta", "Inner"));
        inner.Created.Should().Be(T0);
        _tmp.ReadFile("P/Notes/Zeta/Inner/_folder.md").Should().Be("---\ncreated: 2026-09-11T10:15:00+00:00\n---\n");
        _store.NextFolderName(notes, null).Should().Be("New folder");
        await _store.CreateFolderAsync(notes, null, "New folder");
        _store.NextFolderName(notes, null).Should().Be("New folder 2");
    }

    [Fact]
    public async Task CreateFolder_rejects_duplicates_other_list_types_and_foreign_parents()
    {
        var notes = await NewNotes();
        var issues = await _store.CreateListAsync(notes.Project, "Issues", ListType.Issues);
        var other = await _store.CreateListAsync(notes.Project, "Notes 2", ListType.Notes);
        var a = await _store.CreateFolderAsync(notes, null, "A");

        await FluentActions.Awaiting(() => _store.CreateFolderAsync(notes, null, "a")).Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Awaiting(() => _store.CreateFolderAsync(issues, null, "A")).Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Awaiting(() => _store.CreateFolderAsync(other, a, "B")).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(() => _store.CreateFolderAsync(notes, null, " ")).Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task Notes_are_created_and_saved_inside_their_folder_and_move_with_it()
    {
        var notes = await NewNotes();
        var recipes = await _store.CreateFolderAsync(notes, null, "Recipes");
        var sweet = await _store.CreateFolderAsync(notes, recipes, "Sweet");

        var top = await _store.CreateItemAsync(notes, new Note { Title = "Top" });
        var pancakes = await _store.CreateItemAsync(notes, new Note { Title = "Pancakes", Folder = sweet });

        top.Id.Should().Be(1);
        pancakes.Id.Should().Be(2, "ids are unique per list, not per folder");
        pancakes.FilePath.Should().Be(_tmp.Sub("P", "Notes", "Recipes", "Sweet", "0002-pancakes.md"));
        sweet.Items.Should().Equal(pancakes);

        // Changing the folder and saving moves the file.
        pancakes.Folder = recipes;
        await _store.SaveItemAsync(pancakes);
        pancakes.FilePath.Should().Be(_tmp.Sub("P", "Notes", "Recipes", "0002-pancakes.md"));
        File.Exists(_tmp.Sub("P", "Notes", "Recipes", "Sweet", "0002-pancakes.md")).Should().BeFalse();

        // ... and so does a title change inside a folder.
        pancakes.Title = "Crêpes";
        await _store.SaveItemAsync(pancakes);
        pancakes.FilePath.Should().Be(_tmp.Sub("P", "Notes", "Recipes", "0002-crepes.md"));

        // Renaming / moving the folder rebases the files below it.
        await _store.RenameFolderAsync(recipes, "Cooking");
        recipes.Name.Should().Be("Cooking");
        pancakes.FilePath.Should().Be(_tmp.Sub("P", "Notes", "Cooking", "0002-crepes.md"));
        sweet.Path.Should().Be(_tmp.Sub("P", "Notes", "Cooking", "Sweet"));
        Directory.Exists(_tmp.Sub("P", "Notes", "Recipes")).Should().BeFalse();

        var archive = await _store.CreateFolderAsync(notes, null, "Archive");
        await _store.MoveFolderAsync(recipes, archive);
        recipes.Parent.Should().BeSameAs(archive);
        notes.Folders.Should().Equal(archive);
        archive.Folders.Should().Equal(recipes);
        recipes.RelativePath.Should().Be("Archive/Cooking");
        pancakes.FilePath.Should().Be(_tmp.Sub("P", "Notes", "Archive", "Cooking", "0002-crepes.md"));
        File.Exists(pancakes.FilePath).Should().BeTrue();

        await _store.MoveFolderAsync(recipes, null);
        recipes.Parent.Should().BeNull();
        notes.Folders.Should().Equal(archive, recipes);

        await FluentActions.Awaiting(() => _store.MoveFolderAsync(recipes, sweet)).Should().ThrowAsync<InvalidOperationException>("cannot move into itself");

        // A folder of another list is ignored on create.
        var other = await _store.CreateListAsync(notes.Project, "Other", ListType.Notes);
        var stray = await _store.CreateItemAsync(other, new Note { Title = "Stray", Folder = sweet });
        stray.Folder.Should().BeNull();
        stray.FilePath.Should().Be(_tmp.Sub("P", "Other", "0001-stray.md"));

        // Everything above survives a reload.
        var reloaded = (await _tmp.NewStore(_time).LoadProjectAsync(notes.Project.Path))!;
        var again = reloaded.Lists.Single(l => l.Name == "Notes");
        again.Items.Select(i => i.Id).Should().Equal(1, 2);
        again.Items.Single(i => i.Id == 2).Folder!.RelativePath.Should().Be("Cooking");
        again.AllFolders().Select(f => f.RelativePath).Should().Equal("Archive", "Cooking", "Cooking/Sweet");
    }

    [Fact]
    public async Task DeleteFolder_removes_the_directory_and_detaches_the_notes_below_it()
    {
        var notes = await NewNotes();
        var recipes = await _store.CreateFolderAsync(notes, null, "Recipes");
        var sweet = await _store.CreateFolderAsync(notes, recipes, "Sweet");
        var top = await _store.CreateItemAsync(notes, new Note { Title = "Top" });
        var soup = await _store.CreateItemAsync(notes, new Note { Title = "Soup", Folder = recipes });
        var pancakes = await _store.CreateItemAsync(notes, new Note { Title = "Pancakes", Folder = sweet });

        await _store.DeleteFolderAsync(recipes);

        Directory.Exists(recipes.Path).Should().BeFalse();
        notes.Folders.Should().BeEmpty();
        notes.Items.Should().Equal(top);
        soup.List.Should().BeNull();
        pancakes.List.Should().BeNull();
        notes.NextId.Should().Be(4, "ids are never reused");
    }

    [Fact]
    public async Task SaveFolder_writes_the_description_and_keeps_unknown_keys()
    {
        var notes = await NewNotes();
        _tmp.WriteFile("P/Notes/Recipes/_folder.md", "---\ncreated: 2026-01-02T00:00:00+00:00\ncolor: red\n---\nold\n");
        var reloaded = (await _tmp.NewStore(_time).LoadProjectAsync(notes.Project.Path))!;
        var recipes = reloaded.Lists.Single().Folders.Single();

        recipes.Description = "Things to cook\n";
        await _store.SaveFolderAsync(recipes);

        _tmp.ReadFile("P/Notes/Recipes/_folder.md").Should().Be("---\ncreated: 2026-01-02T00:00:00+00:00\ncolor: red\n---\n\nThings to cook\n");
    }

    [Fact]
    public async Task List_rename_and_project_rename_rebase_folders_and_their_notes()
    {
        var notes = await NewNotes();
        var recipes = await _store.CreateFolderAsync(notes, null, "Recipes");
        var soup = await _store.CreateItemAsync(notes, new Note { Title = "Soup", Folder = recipes });

        await _store.RenameListAsync(notes, "Ideas");
        recipes.Path.Should().Be(_tmp.Sub("P", "Ideas", "Recipes"));
        soup.FilePath.Should().Be(_tmp.Sub("P", "Ideas", "Recipes", "0001-soup.md"));

        await _store.RenameProjectAsync(notes.Project, "Q");
        recipes.Path.Should().Be(_tmp.Sub("Q", "Ideas", "Recipes"));
        soup.FilePath.Should().Be(_tmp.Sub("Q", "Ideas", "Recipes", "0001-soup.md"));
        File.Exists(soup.FilePath).Should().BeTrue();
    }

    [Fact]
    public async Task MoveItem_to_another_list_lands_at_its_top_level()
    {
        var notes = await NewNotes();
        var recipes = await _store.CreateFolderAsync(notes, null, "Recipes");
        var soup = await _store.CreateItemAsync(notes, new Note { Title = "Soup", Folder = recipes });
        var other = await _store.CreateListAsync(notes.Project, "Other", ListType.Notes);

        var moved = await _store.MoveItemAsync(soup, other);

        moved.Folder.Should().BeNull();
        moved.FilePath.Should().Be(_tmp.Sub("P", "Other", "0001-soup.md"));
        File.Exists(_tmp.Sub("P", "Notes", "Recipes", "0001-soup.md")).Should().BeFalse();
    }

    // ---------------------------------------------------------------- reloading after external changes

    [Fact]
    public async Task ReloadList_picks_up_folders_added_renamed_and_removed_on_disk()
    {
        var notes = await NewNotes();
        var recipes = await _store.CreateFolderAsync(notes, null, "Recipes");
        var soup = await _store.CreateItemAsync(notes, new Note { Title = "Soup", Folder = recipes });
        var gone = await _store.CreateFolderAsync(notes, null, "Gone");
        var lost = await _store.CreateItemAsync(notes, new Note { Title = "Lost", Folder = gone });

        Directory.Delete(gone.Path, recursive: true);
        Directory.Move(recipes.Path, _tmp.Sub("P", "Notes", "recipes"));
        _tmp.WriteFile("P/Notes/recipes/Sweet/0005-pancakes.md", "---\nid: 5\ntitle: Pancakes\n---\n");
        _tmp.WriteFile("P/Notes/recipes/_folder.md", "---\n---\nnew description\n");

        var same = await _store.ReloadListAsync(notes);

        same.Should().BeSameAs(notes);
        notes.Folders.Should().ContainSingle().Which.Should().BeSameAs(recipes, "the instance is kept");
        recipes.Name.Should().Be("recipes");
        recipes.Description.Should().Be("new description\n");
        soup.List.Should().BeSameAs(notes);
        soup.FilePath.Should().Be(_tmp.Sub("P", "Notes", "recipes", "0001-soup.md"));
        var sweet = recipes.Folders.Should().ContainSingle().Subject;
        notes.Items.Single(i => i.Id == 5).Folder.Should().BeSameAs(sweet);
        lost.List.Should().BeNull();
        notes.Items.Select(i => i.Id).Should().Equal(1, 5);
        notes.NextId.Should().Be(6);
    }

    [Fact]
    public async Task ReloadItem_follows_a_file_moved_between_folders()
    {
        var notes = await NewNotes();
        var recipes = await _store.CreateFolderAsync(notes, null, "Recipes");
        var soup = await _store.CreateItemAsync(notes, new Note { Title = "Soup" });

        File.Move(soup.FilePath, _tmp.Sub("P", "Notes", "Recipes", "0001-soup.md"));
        var result = await _store.ReloadItemAsync(notes, _tmp.Sub("P", "Notes", "Recipes", "0001-soup.md"));

        result.Kind.Should().Be(ItemReloadKind.Changed);
        result.Previous.Should().BeSameAs(soup);
        result.Item!.Folder.Should().BeSameAs(recipes);
        notes.Items.Should().Equal(result.Item);
    }
}
