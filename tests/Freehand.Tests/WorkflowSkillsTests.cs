using System.Text.Json;
using Freehand.Core;
using Freehand.Core.Workflows;
using Xunit;

namespace Freehand.Tests;

public sealed class WorkflowSkillsTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("freehand-workflow-skills-");
    private string Project => Path.Combine(this.root.FullName, "project");
    private string Home => Path.Combine(this.root.FullName, "home");
    private DirectionCatalog Catalog => new(this.Project, this.Home);

    public void Dispose() => this.root.Delete(recursive: true);

    [Fact]
    public void BaseProfiles_AreEmbeddedAndReserved()
    {
        Assert.Equal(["planner", "interviewer", "researcher", "specifier", "verifier"], RoleCatalog.Names);
        foreach (string role in RoleCatalog.Names)
        {
            string body = RoleCatalog.Get(role);
            Assert.Contains($"name: {role}", body);
            Assert.True(body.Length > 500);
        }
        Assert.Throws<ArgumentException>(() => RoleCatalog.Get("other"));
        var empty = this.Catalog.Select("Проверка");
        Assert.Empty(empty.Choices);
        Assert.Contains("interviewer", empty.Describe());
        this.Create("planner");
        Assert.DoesNotContain("Сохранить слои", RoleCatalog.Get("planner"));
        Assert.DoesNotContain(SkillRegistry.Discover(this.Project, this.Home).Skills,
            s => s.FilePath.StartsWith(this.root.FullName, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Graph_RejectsCyclesUnknownParentsAndDuplicateTopics()
    {
        var a = new QuestionNode("a", "Первый?") { When = [new("b", [])] };
        var b = new QuestionNode("b", "Второй?") { When = [new("a", [])] };
        Assert.Throws<ArgumentException>(() => new QuestionGraph([a, b]));
        Assert.Throws<ArgumentException>(() => new QuestionGraph([a]));
        Assert.Throws<ArgumentException>(() => new QuestionGraph([a, a]));
    }

    [Fact]
    public void SharedQuestion_RemainsAnsweredWhileEitherParentIsActive()
    {
        var graph = new QuestionGraph([
            new("address", "Куда отправить?") { When = [new("mail", ["да"]), new("sms", ["да"])] },
            new("mail", "Электронная почта?"), new("sms", "SMS?")
        ]);
        var decisions = new DecisionEngine(graph);
        Assert.False(decisions.IsActive("address"));
        decisions.Set("mail", "да");
        decisions.Set("address", "Сотрудникам");
        decisions.Set("sms", "да");
        decisions.Set("mail", "нет");
        Assert.Equal("Сотрудникам", decisions.Value("address"));
        decisions.Set("sms", "нет");
        Assert.Null(decisions.Value("address"));
        Assert.Single(decisions.History, h => h.Key == "address");
    }

    [Fact]
    public void Channels_ChangesKeepCommonAnswersAndReactivateUnchangedDecisions()
    {
        var interview = InterviewEngine.Start("Добавить уведомления о публикации");
        Assert.Equal("channels", interview.Current?.Key);
        interview.Answer("1, 2; recipients: редакторы");
        Assert.Equal("events", interview.Current?.Key);
        interview.Answer("Публикация статьи");
        Assert.Equal("sender", interview.Current?.Key);
        interview.Answer("Редакция журнала");
        interview.Answer("/edit channels только приложение");
        Assert.DoesNotContain("Редакция журнала", interview.Summary());
        Assert.Contains("редакторы", interview.Summary());
        Assert.Contains("Публикация статьи", interview.Summary());
        Assert.False(interview.ApplyModel("""{"next":"sender","text":"Кто отправит письмо?"}"""));
        Assert.False(interview.ApplyModel("""{"next":"recipients"}"""));
        var restored = InterviewEngine.Restore(interview.SaveState());
        Assert.Equal(interview.Prompt, restored.Prompt);
        restored.Answer("/edit channels оба");
        Assert.Contains("Редакция журнала", restored.Summary());
        Assert.Equal("acceptance", restored.Current?.Key);
        restored.Answer("Два сообщения для редактора");
        Assert.Null(restored.Current);
        Assert.True(restored.ApplyModel("""{"done":true}"""));
        Assert.Equal(3, restored.Decisions.History.Count(x => x.Key == "channels"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("/edit ")]
    [InlineData("/edit  /edit ")]
    [InlineData("/edit gameplay ")]
    [InlineData("/edit [gameplay] ")]
    public void Interview_AnswerClosesCurrentQuestionOnce_EvenWithOldEditButton(string prefix)
    {
        const string answer = "Выбор предоставляю тебе. При развитии клеток должны создаваться макроорганизмы.";
        var interview = InterviewEngine.Start("Создай игру про клетки");
        Assert.Equal("gameplay", interview.Current?.Key);
        interview.Answer(prefix + answer);
        var restored = InterviewEngine.Restore(interview.SaveState());
        Assert.Equal(answer, Assert.Single(restored.Decisions.History, h => h.Key == "gameplay").Value);
        Assert.Equal("acceptance", restored.Current?.Key);
        Assert.False(restored.ApplyModel("""{"next":"gameplay"}"""));
        restored.Answer("/edit gameplay Выбор мышью");
        Assert.Equal("Выбор мышью", restored.Decisions.Value("gameplay"));
        Assert.Equal("acceptance", restored.Current?.Key);
        restored.Answer("Проверить развитие двух клеток");
        Assert.Null(restored.Current);
        Assert.Throws<ArgumentException>(() => restored.Answer("/edit Выбор предоставляю тебе"));
    }

    [Theory]
    [InlineData("/edit")]
    [InlineData("/edit /edit")]
    [InlineData("/edit gameplay")]
    [InlineData("/edit /approve")]
    [InlineData("/edit [несуществующий] текст")]
    [InlineData("/edit acceptance тест")]
    public void Interview_InvalidEditKeepsCurrentQuestionAndHistory(string input)
    {
        var interview = InterviewEngine.Start("Создай игру про клетки");
        var before = interview.SaveState();
        Assert.Throws<ArgumentException>(() => interview.Answer(input));
        Assert.Equal(before, interview.SaveState());
    }

    [Fact]
    public void Ambiguity_PersistsUntilClarified_AndInvalidModelAnswerDoesNotMutateGraph()
    {
        var interview = InterviewEngine.Start("Добавить уведомления в Freehand");
        interview.Answer("да");
        var text = interview.SaveState();
        Assert.Contains("Уточните", InterviewEngine.Restore(text).Prompt);
        Assert.False(interview.ApplyModel("""{"next":"acceptance","optional":{"channels":"почта"}}"""));
        Assert.False(interview.ApplyModel("""{"next":"sender"}"""));
        Assert.False(interview.ApplyModel("""{"done":true}"""));
        Assert.False(interview.ApplyModel("Ответ готов"));
        Assert.False(interview.ApplyModel("""{"next":"new","questions":[{"key":"new","text":"Что?","when":[{"key":"new","anyOf":[]}]}]}"""));
        Assert.Equal(text, interview.SaveState());
        interview.Answer("оба канала");
        Assert.Equal("recipients", interview.Current?.Key);
        Assert.Throws<ArgumentException>(() => interview.Answer("/edit channels да"));
        Assert.Equal("recipients", InterviewEngine.Restore(interview.SaveState()).Current?.Key);
    }

    [Fact]
    public void HybridProfiles_MergeAccessAndAllowFreeformQuestionsAndEarlyDecisions()
    {
        var interview = InterviewEngine.Start("Добавить API и веб-приложение для просмотра образцов");
        Assert.Single(interview.Decisions.Graph.Nodes, n => n.Key == "access");
        interview.Answer("только чтение");
        Assert.False(interview.Decisions.IsActive("duplicates"));
        var unknown = InterviewEngine.Start("Сопоставить образцы коллекции по индексу");
        Assert.True(unknown.ApplyModel("""
            {"next":"format","text":"Как записать результат?",
             "questions":[{"key":"format","text":"В каком формате?","options":["таблица","текст"]},
                          {"key":"columns","text":"Какие столбцы нужны?","when":[{"key":"format","anyOf":["таблица"]}]}]}
            """));
        Assert.Contains("Как записать результат", unknown.Prompt);
        unknown.Answer("1");
        Assert.True(unknown.ApplyModel("""{"next":"columns","text":"Какие столбцы нужны?"}"""));
        unknown.Answer("Код, класс, категория");
        Assert.False(unknown.ApplyModel("""{"known":{"acceptance":"несуществующая цитата"},"done":true}"""));
        Assert.True(unknown.ApplyModel("""{"known":{"acceptance":"Код, класс, категория"},"optional":{"limits":"Взять настройки проекта"},"done":true}"""));
        Assert.Contains("Предложения по второстепенным деталям", unknown.Summary());
        Assert.DoesNotContain("Взять настройки", unknown.MatchingText);
        Assert.Null(InterviewEngine.Start("Переименовать файл. Проверка: новое имя видно в списке").Current);
    }

    [Fact]
    public void Wizard_RestoresChangesRevisitsDependentBranchesAndPreservesActiveInterview()
    {
        var interview = InterviewEngine.Start("Добавить уведомления в Freehand");
        string state = interview.SaveState();
        var builder = new SkillBuilderSession(this.Catalog);
        foreach (var input in new[] { "новое", "Окна", "C#", "Avalonia", "1", "интерфейс", "все", "Какой режим?", "Слои", "-", "Окно открыто", "Запуск", "-" })
        {
            builder.Submit(input);
            builder = new SkillBuilderSession(this.Catalog, builder.SaveState());
        }
        Assert.Contains("Предварительный просмотр", builder.Prompt);
        Assert.Contains("[avalonia]", builder.Prompt);
        Assert.Contains("[architecture]", builder.Submit("/edit language Rust"));
        Assert.DoesNotContain("[avalonia]", builder.Submit("egui"));
        Assert.Contains("egui", builder.Prompt);
        Assert.Contains("Какой режим?", builder.Prompt);
        Assert.DoesNotContain("Avalonia", builder.Prompt);
        builder.Submit("/cancel");
        Assert.True(builder.IsFinished);
        Assert.Empty(this.Catalog.List());
        Assert.Equal(interview.Prompt, InterviewEngine.Restore(state).Prompt);
    }

    [Theory]
    [InlineData("новое", "исправление ошибки", "все", "проект", "сохранить")]
    [InlineData("new", "2", "all", "project", "save")]
    public void Wizard_PublishesOnlyAfterExplicitSave(string verb, string task, string roles, string scope, string save)
    {
        var builder = new SkillBuilderSession(this.Catalog);
        Assert.True(builder.IsMenu);
        foreach (var input in new[] { verb, "Формы Avalonia", "C#", "Avalonia", "MVVM", task, roles, "Как повторить?; Что сохранить?",
                     "Изменить модель представления", "Клавиатура", "Работает отправка", "Нажать Enter", scope })
        {
            builder.Submit(input);
            builder = new(this.Catalog, builder.SaveState());
        }
        Assert.Null(builder.Current);
        Assert.False(builder.IsMenu);
        builder.Submit("сохранить позже");
        Assert.Empty(this.Catalog.List());
        Assert.False(builder.IsFinished);
        builder.Submit(save);
        Assert.True(builder.IsFinished);
        var direction = Assert.Single(new SkillBuilderSession(this.Catalog).Entries).Direction;
        Assert.Equal(2, direction.Questions.Length);
        Assert.Equal(RoleCatalog.Names, direction.Roles);
        Assert.True(Assert.Single(this.Catalog.Select("Исправить форму C# Avalonia").Choices).Selected);
        Assert.False(Assert.Single(this.Catalog.Select("Исправить форму C++ Avalonia").Choices).Selected);
    }

    [Fact]
    public void Catalog_MatchesLanguageAndTaskSeparatelyAndPersistsExclusions()
    {
        this.Create("C#", "C#");
        this.Create("C++", "C++");
        this.Create("Сервис", "C#", task: "API");
        this.Create("Сервис", "C#", global: true, task: "API");
        Assert.Equal(4, this.Catalog.List().Select(e => e.Direction.Id).Distinct().Count());
        var sibling = new DirectionCatalog(Path.Combine(this.root.FullName, "other"), this.Home);
        Assert.True(Assert.Single(sibling.List()).Direction.Global);
        File.WriteAllText(Path.Combine(this.Project, "Api.cs"), "");
        var csharp = this.Catalog.Select("Исправить форму");
        var selected = Assert.Single(csharp.Choices, c => c.Selected);
        Assert.Equal("C#", selected.Direction.Name);
        Assert.Contains("в проекте", selected.Reason);
        var cpp = this.Catalog.Select("Исправить форму C++", csharp);
        Assert.Equal("C++", Assert.Single(cpp.Choices, c => c.Selected).Direction.Name);
        Assert.True(cpp.SelectionChanged(csharp));
        var excluded = this.Catalog.Select("C#", cpp, "-" + selected.Direction.Id);
        Assert.DoesNotContain(excluded.Choices, c => c.Selected);
        Assert.DoesNotContain(this.Catalog.Select("C#", excluded).Choices, c => c.Selected);
        var index = Array.FindIndex(excluded.Choices, x => x.Direction.Id == selected.Direction.Id);
        var manual = this.Catalog.Select("C#", excluded, "+" + (index + 1));
        Assert.True(Assert.Single(manual.Choices, c => c.Selected).Selected);
        Assert.DoesNotContain("Сохранить слои", manual.Describe());
        Assert.Contains("Сохранить слои", manual.ForRole("specifier"));
        Assert.Empty(manual.ForRole("coder"));
    }

    [Fact]
    public void Catalog_EditingFreezesRulesDetectsStaleWriterAndKeepsVersionsSeparate()
    {
        this.Create("Уведомления");
        var snapshot = this.Catalog.Select("C#");
        var old = Assert.Single(this.Catalog.List());
        string folder = Path.Combine(this.Project, ".freehand", "directions", old.Direction.Id.ToString());
        Assert.True(File.Exists(Path.Combine(folder, "1", "tree.json")));
        foreach (var role in RoleCatalog.Names)
            Assert.True(File.Exists(Path.Combine(folder, "1", "roles", role, "SKILL.md")));
        var editor = new SkillBuilderSession(this.Catalog);
        editor.Submit("изменить 1");
        Assert.Contains("Сохранить слои → Новый подход", editor.Submit("/edit design Новый подход"));
        var stale = new SkillBuilderSession(this.Catalog, editor.SaveState());
        Assert.Contains("v2", editor.Submit("сохранить"));
        Assert.Contains("изменено другим", stale.Submit("сохранить"));
        Assert.False(stale.IsFinished);
        Assert.Contains("Новый подход", this.Catalog.Select("C#").ForRole("planner"));
        new SkillBuilderSession(this.Catalog).Submit("выключить 1");
        Assert.Empty(this.Catalog.Select("C#").Choices);
        new SkillBuilderSession(this.Catalog).Submit("включить 1");
        Assert.True(Assert.Single(this.Catalog.List()).Enabled);
        File.Delete(Path.Combine(folder, "1", "roles", "planner", "SKILL.md"));
        var pinned = JsonSerializer.Deserialize<SkillSetSnapshot>(JsonSerializer.Serialize(snapshot))!;
        var current = this.Catalog.Select("C#", pinned);
        Assert.False(current.SelectionChanged(snapshot));
        Assert.Contains("Сохранить слои", current.ForRole("planner"));
        Assert.DoesNotContain("Новый подход", current.ForRole("planner"));
    }

    [Fact]
    public void Interview_ApprovedSkillAddsAQuestionAndRemovingItPreservesUserDecisions()
    {
        this.Create("Направление");
        var selected = this.Catalog.Select("C#");
        var interview = InterviewEngine.Start("Добавить уведомления на C#", selected);
        interview.Answer("оба");
        interview.Answer("администраторы");
        interview.Answer("публикация");
        interview.Answer("организация");
        Assert.Contains("Какой режим", interview.Prompt);
        interview.UpdateSkills(this.Catalog.Select("C#", selected, "-1"));
        Assert.DoesNotContain("Какой режим", interview.Prompt);
        Assert.Contains("администраторы", interview.Summary());
        Assert.Equal("acceptance", interview.Current?.Key);
    }

    private void Create(string name, string language = "C#", bool global = false, string task = "-")
    {
        var builder = new SkillBuilderSession(this.Catalog);
        foreach (var answer in new[] { name, language, "-", task, "все", "Какой режим?", "Сохранить слои", "-", "Видно", "Проверить", global ? "2" : "-" })
            builder.Submit(answer);
        Assert.Contains("Предварительный просмотр", builder.Prompt);
        Assert.Contains("Сохранено", builder.Submit("сохранить"));
        Assert.True(builder.IsFinished);
    }
}
