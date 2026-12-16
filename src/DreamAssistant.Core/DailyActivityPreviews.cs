using System.Globalization;
using System.Text.Json;

namespace DreamAssistant.Core;

public sealed record AlchemyBoardPreview(int[][] Rows, int Empty, int Residue, IReadOnlyDictionary<int, int> Tiers)
{
    // Local practice only. The player specifies the three cells and result position.
    public string Practice(int[] positions, int tier = 1)
    {
        var cells = Rows.SelectMany(r => r).ToArray();
        if (positions.Length is not (1 or 3) || positions.Distinct().Count() != positions.Length ||
            positions.Any(p => p < 0 || p >= cells.Length)) throw new ArgumentException("请选择一个空格、丹渣或三颗同阶丹药。");
        int original = cells[positions[0]];
        if (positions.Length == 3)
        {
            if (original is < 1 or >= 99 || positions.Any(p => cells[p] != original))
                throw new ArgumentException("请选择三颗相同品阶的丹药。");
            cells[positions[0]] = cells[positions[1]] = 0;
            cells[positions[2]] = original + 1;
        }
        else if (original == -1) cells[positions[0]] = 0;
        else if (original == 0 && tier is >= 1 and <= 99) cells[positions[0]] = tier;
        else throw new ArgumentException("只能在空格放置丹药。");
        return string.Join("\n", cells.Chunk(Rows[0].Length).Select(row =>
            string.Join(" ", row.Select(v => v switch { -1 => "X", 0 => ".", _ => v.ToString(CultureInfo.InvariantCulture) }))));
    }

    // Tips.xml 596/597. Practice sessions never grant items.
    public static int RewardEstimate(uint score) => score switch
    {
        < 5000 => 24, < 10000 => 28, < 20000 => 32, < 45000 => 36, _ => 40
    };

    public static AlchemyBoardPreview Parse(string input)
    {
        var rows = input.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (rows.Length is < 2 or > 9) throw new FormatException("棋盘需要 2 到 9 行。");
        var board = rows.Select(row => row.Split([' ', '\t', ',', '，'], StringSplitOptions.RemoveEmptyEntries)
            .Select(ParseCell).ToArray()).ToArray();
        if (board[0].Length is < 2 or > 9 || board.Any(row => row.Length != board[0].Length))
            throw new FormatException("棋盘每行需要有相同的格数，范围为 2 到 9 列。");
        var cells = board.SelectMany(row => row).ToArray();
        var tiers = cells.Where(tier => tier > 0).GroupBy(tier => tier).OrderBy(group => group.Key)
            .ToDictionary(group => group.Key, group => group.Count());
        return new(board, cells.Count(cell => cell == 0), cells.Count(cell => cell == -1), tiers);

        static int ParseCell(string cell)
        {
            if (cell is "." or "·") return 0;
            if (cell.Equals("x", StringComparison.OrdinalIgnoreCase)) return -1;
            if (int.TryParse(cell, NumberStyles.None, CultureInfo.InvariantCulture, out int tier) && tier is >= 0 and <= 99) return tier;
            throw new FormatException("格子填写数字、. 或 X。");
        }
    }
}

public readonly record struct SurvivalAttributes(int Health, int Power, int Wisdom, int Charm, int Luck, int Smart)
{
    public int this[int stat] => stat switch
    {
        0 => Health, 1 => Power, 2 => Wisdom, 3 => Charm, 4 => Luck, 5 => Smart,
        _ => throw new ArgumentOutOfRangeException(nameof(stat))
    };

    public SurvivalAttributes Add(int stat, int delta)
    {
        int value = Math.Max(0, this[stat] + delta);
        return stat switch
        {
            0 => this with { Health = value }, 1 => this with { Power = value }, 2 => this with { Wisdom = value },
            3 => this with { Charm = value }, 4 => this with { Luck = value }, _ => this with { Smart = value }
        };
    }

    public static SurvivalAttributes From(IReadOnlyList<int> values) => new(values[0], values[1], values[2], values[3], values[4], values[5]);
}

public sealed record SurvivalStarter(int Id, int[] Values);
public sealed record SurvivalQuestionReference(int Id, string Label)
{
    public string Display => $"{Id} · {Label}";
}
public sealed record SurvivalStep(int QuestionId, int Answer, bool Succeeded, int Score,
    SurvivalAttributes Before, SurvivalAttributes After);
public sealed record SurvivalRoute(int Score, IReadOnlyList<SurvivalStep> Steps, SurvivalAttributes FinalAttributes);

public static class SurvivalPreview
{
    private sealed record Choice(int[][] Minimums, int[][] Success, int[][] Failure);
    private sealed record Question(int Id, string Label, int SuccessScore, int FailureScore, Choice[] Options);
    private sealed record PreviewData(Dictionary<string, string> SourceSha256, Question[] Questions, SurvivalStarter[] Starters);
    private readonly record struct Path(int Score, int Answers, int Count);
    private static readonly Lazy<PreviewData> Data = new(Load);
    private static readonly Lazy<Dictionary<int, Question>> Questions = new(() => Data.Value.Questions.ToDictionary(question => question.Id));

    public static IReadOnlyList<SurvivalStarter> Starters => Data.Value.Starters;
    public static IReadOnlyList<SurvivalQuestionReference> QuestionReferences { get; } = Array.AsReadOnly(
        Data.Value.Questions.Select(question => new SurvivalQuestionReference(question.Id, question.Label)).ToArray());
    public static bool HasQuestion(int id) => Questions.Value.ContainsKey(id);

    public static SurvivalRoute? Solve(IReadOnlyList<int> ids, SurvivalAttributes initial)
    {
        if (ids.Count is < 1 or > 10 || ids.Any(id => !HasQuestion(id))) throw new ArgumentException("题目序列无效。", nameof(ids));
        if (Enumerable.Range(0, 6).Any(stat => initial[stat] is < 0 or > 1000))
            throw new ArgumentOutOfRangeException(nameof(initial));
        if (initial.Health == 0) return null;
        var questions = ids.Select(id => Questions.Value[id]).ToArray();
        var memo = new Dictionary<(int Index, SurvivalAttributes State), Path>();
        var winner = Best(0, initial);
        var steps = new List<SurvivalStep>(winner.Count);
        var state = initial;
        for (int index = 0; index < winner.Count; index++)
        {
            int option = (winner.Answers >> (index * 2)) & 3;
            var question = questions[index];
            var result = Apply(question, state, option);
            steps.Add(new(question.Id, option + 1, result.Succeeded, result.Score, state, result.State));
            state = result.State;
        }
        return new(winner.Score, steps.AsReadOnly(), state);

        Path Best(int index, SurvivalAttributes state)
        {
            if (index == questions.Length || state.Health == 0) return new(0, 0, 0);
            if (memo.TryGetValue((index, state), out var cached)) return cached;
            var best = Follow(index, state, 0);
            for (int option = 1; option < 4; option++)
            {
                var route = Follow(index, state, option);
                if (route.Score > best.Score) best = route;
            }
            if (memo.Count < 200_000) memo[(index, state)] = best;
            return best;
        }

        Path Follow(int index, SurvivalAttributes state, int option)
        {
            var result = Apply(questions[index], state, option);
            var next = Best(index + 1, result.State);
            return new(result.Score + next.Score, option | (next.Answers << 2), next.Count + 1);
        }
    }

    private static (bool Succeeded, int Score, SurvivalAttributes State) Apply(Question question, SurvivalAttributes state, int option)
    {
        var choice = question.Options[option];
        bool succeeded = choice.Minimums.All(condition => state[condition[0]] >= condition[1]);
        foreach (var change in succeeded ? choice.Success : choice.Failure) state = state.Add(change[0], change[1]);
        return (succeeded, succeeded ? question.SuccessScore : question.FailureScore, state);
    }

    private static PreviewData Load()
    {
        using var stream = typeof(SurvivalPreview).Assembly.GetManifestResourceStream("DreamAssistant.Core.Data.survival-preview.json")
            ?? throw new InvalidDataException("缺少生存推衍规则。");
        var data = JsonSerializer.Deserialize<PreviewData>(stream, JsonFormat.Options)
            ?? throw new InvalidDataException("生存推衍规则为空。");
        if (data.SourceSha256 is not { Count: 2 } || data.Questions is not { Length: > 0 } || data.Starters is not { Length: > 0 })
            throw new InvalidDataException("生存推衍规则不完整。");
        return data;
    }
}
