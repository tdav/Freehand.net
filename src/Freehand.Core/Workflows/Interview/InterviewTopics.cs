using System.Text.RegularExpressions;

namespace Freehand.Core.Workflows;

/// <summary>Шаблоны задают темы. Интервьюер выбирает формулировку и добавляет вопросы для конкретной задачи.</summary>
internal static class InterviewTopics
{
    public static DecisionEngine Create(string request, SkillSetSnapshot? skills)
    {
        var nodes = new Dictionary<string, QuestionNode>();
        bool Has(params string[] roots) => roots.Any(r => request.Contains(r, StringComparison.OrdinalIgnoreCase));

        void Add(string key, string text, int priority, string[]? options = null, QuestionCondition[]? when = null, bool many = false)
        {
            nodes.TryAdd(key, new(key, text)
            {
                Priority = priority,
                Required = priority > 0,
                Options = options ?? [],
                When = when ?? [],
                Multiple = many
            });
        }

        Add("goal", "Что пользователь должен суметь сделать после изменения?", 100);
        Add("data", "Что должно сохраниться после закрытия приложения?", 0);
        Add("interaction", "Что должен увидеть пользователь после действия?", 0);
        Add("quality", "Какой предел времени отклика или расхода ресурсов обязателен?", 0);
        Add("dependencies", "Без каких внешних сервисов решение должно работать?", 0);
        Add("errors", "Что должно произойти, если операция прервётся?", 0);
        Add("limits", "Какие ограничения обязательны для решения?", 0);
        Add("terms", "Как различать похожие понятия в этой задаче?", 0);
        Add("acceptance", "На каком примере можно проверить готовность результата?", 10);
        Add("gaps", "Какое оставшееся предположение может изменить решение?", 0);

        if (Has("уведомлен", "notification", "оповещен"))
        {
            Add("channels", "Где получатели должны видеть уведомления?", 95, ["приложение", "почта"], many: true);
            QuestionCondition[] shared = [new("channels", [])];
            Add("recipients", "Кому предназначены уведомления?", 85, when: shared);
            Add("events", "При каких событиях нужны уведомления?", 80, when: shared);
            Add("sender", "Какого отправителя указывать в письмах?", 65, when: [new("channels", ["почта"])]);
        }
        if (Has("перезапуск", "возобнов", "resume", "восстановлен"))
        {
            Add("devices", "Где нужно продолжать работу после перезапуска?", 92, ["на одном компьютере", "на нескольких устройствах"]);
            Add("conflict", "Как разрешать одновременные изменения на разных устройствах?", 75,
                when: [new("devices", ["на нескольких устройствах"])]);
        }

        if (Has("настольн", "avalonia", "desktop", "wpf"))
        {
            Add("platform", "Какие операционные системы должны поддерживаться?", 82, ["Windows", "macOS", "Linux"], many: true);
            Add("offline", "Нужна ли работа без сети?", 0, ["да", "нет"]);
            Add("offlineData", "Какие данные накапливать локально до восстановления связи?", 60, when: [new("offline", ["да"])]);
        }
        if (Has("api", "эндпоинт", "rest ", "grpc"))
        {
            Add("operations", "Какие операции доступны через API?", 88, ["чтение", "запись"], many: true);
            Add("access", "Кому и с какими правами доступна функция?", 70);
            Add("duplicates", "Как обрабатывать повторный запрос записи?", 60, when: [new("operations", ["запись"])]);
            Add("versions", "Какие версии API и лимиты запросов учитывать?", 0);
        }
        if (Has("консол", "командн", "cli ", "терминал"))
        {
            Add("console", "Как будут запускать команду?", 85, ["вручную", "из сценария"], many: true);
            Add("exit", "Какие коды выхода и формат ошибок ожидает сценарий?", 65, when: [new("console", ["из сценария"])]);
            Add("menu", "Какие действия нужны в интерактивном меню?", 0, when: [new("console", ["вручную"])]);
        }
        if (Has("веб-", "сайт", "браузер", "web app"))
        {
            Add("browsers", "В каких браузерах и на каких устройствах должен работать сайт?", 65);
            Add("access", "Кому и с какими правами доступна функция?", 70);
            Add("index", "Какие страницы могут попадать в результаты поиска?", 0);
        }
        if (Has("мобильн", "android", "ios "))
        {
            Add("platform", "Какие мобильные платформы поддержать?", 82, ["Android", "iOS"], many: true);
            Add("permissions", "Какие разрешения устройства допустимы и что делать при отказе?", 60);
        }
        if (Has("экран", "панел", "кнопк", "форму", "окно", "интерфейс"))
        {
            Add("navigation", "Что происходит после основного действия?", 76, ["остаёмся на экране", "переход"]);
            Add("destination", "Какой экран открыть?", 62, when: [new("navigation", ["переход"])]);
            Add("feedback", "Как показать изменившееся состояние?", 62, when: [new("navigation", ["остаёмся на экране"])]);
        }
        if (Has("ошибк", "дефект", "исправ", "падает", "bug", "crash"))
        {
            Add("failure", "Какими действиями можно воспроизвести ошибку и что происходит сейчас?", 90);
            Add("preserve", "Какое существующее поведение нужно сохранить при исправлении?", 50);
        }
        if (Has("saas", "облачн", "корпоративн"))
        {
            Add("access", "Кому и с какими правами доступна функция?", 70);
            Add("tenant", "Как разграничивать данные организаций?", 65);
        }
        if (Has("sdk", "инструмент разработ", "плагин"))
            Add("install", "В какой среде разработчика и как устанавливается инструмент?", 60);
        if (Has("контроллер", "прошивк", "встроенное устройств", "iot"))
            Add("hardware", "Какое оборудование, питание и каналы связи доступны?", 60);
        if (Has("блокчейн", "blockchain"))
            Add("network", "В какой сети и с какими кошельками должна работать функция?", 60);
        if (Has("игр", "game "))
            Add("gameplay", "Какое действие игрока определяет результат и на какой платформе?", 65);

        foreach (var choice in skills?.Choices ?? [])
        {
            if (!choice.Selected || !choice.Direction.Roles.Contains("interviewer")) continue;
            foreach (var (i, text) in choice.Direction.Questions.Index())
            {
                if (nodes.Values.Any(n => n.Text.Equals(text, StringComparison.OrdinalIgnoreCase))) continue;
                Add($"skill_{choice.Direction.Id:N}_{i}", text, 55);
            }
        }

        var tree = new DecisionEngine(new QuestionGraph([.. nodes.Values]));
        if (request.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 2)
            tree.Set("goal", request, "исходный запрос");
        if (nodes.ContainsKey("channels"))
        {
            if (Has("только в приложении", "только приложение")) tree.Set("channels", "приложение", "исходный запрос");
            else if (Has("только почт", "только по почт")) tree.Set("channels", "почта", "исходный запрос");
            else if (Has("оба канала") || Has("в приложении") && Has("по почт")) tree.Set("channels", "приложение, почта", "исходный запрос");
        }
        if (nodes.ContainsKey("platform") && Has("только windows", "только для windows"))
            tree.Set("platform", "Windows", "исходный запрос");
        if (nodes.ContainsKey("operations") && Has("только чтение", "только для чтения", "read-only"))
            tree.Set("operations", "чтение", "исходный запрос");
        if (nodes.ContainsKey("console") && Has("только из сценария", "автоматический запуск"))
            tree.Set("console", "из сценария", "исходный запрос");
        if (nodes.ContainsKey("devices") && Has("только здесь", "на одном компьютере"))
            tree.Set("devices", "на одном компьютере", "исходный запрос");
        // Mentioning a topic (e.g. "спроси про acceptance") is not an acceptance criterion.
        var check = Regex.Match(request,
            @"\b(?:(?:критерий(?: при[её]мки)?|проверка|acceptance)\s*[:—-]\s*|готово,?\s+если\s+)(\S.*)",
            RegexOptions.IgnoreCase);
        if (check.Success) tree.Set("acceptance", check.Groups[1].Value.Trim(), "исходный запрос");
        return tree;
    }
}
