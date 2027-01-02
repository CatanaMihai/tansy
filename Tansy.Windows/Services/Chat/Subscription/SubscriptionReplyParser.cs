using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tansy.Windows.Models.Desktop;

namespace Tansy.Windows.Services.Chat.Subscription;

internal static class SubscriptionReplyParser
{
    private static readonly Regex SpokenResponseStartPattern = new("\"spokenResponse\"\\s*:\\s*\"", RegexOptions.Compiled);
    private static readonly Regex NoActionsPattern = new("\"actions\"\\s*:\\s*\\[\\s*\\]", RegexOptions.Compiled);

    // Returns null when the reply is cut off or unusable.
    public static AssistantPlanResponse? Parse(string replyText)
    {
        // Claude occasionally corrects itself by writing a second object. The last one counts.
        foreach (string jsonObject in Enumerable.Reverse(FindJsonObjects(replyText)))
        {
            try
            {
                SubscriptionReply? reply = JsonSerializer.Deserialize<SubscriptionReply>(jsonObject, ClaudeDesktopPlanningClient.JsonOptions);
                if (reply?.SpokenResponse is not null)
                {
                    return BuildPlanResponse(reply);
                }
            }
            catch (JsonException)
            {
                // Try the previous object.
            }
        }

        // Claude sometimes just answers in plain words. That is still a good answer.
        string plainAnswer = replyText.Trim();
        return plainAnswer.Length > 0 && plainAnswer.IndexOfAny(['{', '<']) < 0
            ? new AssistantPlanResponse { SpokenResponse = plainAnswer, Plan = DesktopActionPlan.Empty }
            : null;
    }

    // The part of spokenResponse that has arrived so far.
    public static string ExtractPartialSpokenResponse(string partialReplyText, out bool isComplete)
    {
        isComplete = false;
        Match start = SpokenResponseStartPattern.Match(partialReplyText);
        if (!start.Success)
        {
            return "";
        }

        StringBuilder spokenText = new();
        for (int index = start.Index + start.Length; index < partialReplyText.Length; index += 1)
        {
            char character = partialReplyText[index];
            if (character == '"')
            {
                isComplete = true;
                break;
            }

            if (character != '\\')
            {
                spokenText.Append(character);
                continue;
            }

            index += 1;
            if (index >= partialReplyText.Length)
            {
                break;
            }

            if (partialReplyText[index] == 'u')
            {
                if (index + 4 >= partialReplyText.Length)
                {
                    break;
                }

                spokenText.Append((char)Convert.ToInt32(partialReplyText.Substring(index + 1, 4), 16));
                index += 4;
                continue;
            }

            spokenText.Append(partialReplyText[index] is 'n' or 'r' or 't' ? ' ' : partialReplyText[index]);
        }

        return spokenText.ToString();
    }

    // With no actions, the words are the whole answer, so they can be spoken as they arrive.
    // With actions, Tansy waits to find out whether they worked.
    public static bool IsAnswerOnly(string partialReplyText)
    {
        Match noActions = NoActionsPattern.Match(partialReplyText);
        Match spokenResponse = SpokenResponseStartPattern.Match(partialReplyText);
        return noActions.Success && spokenResponse.Success && noActions.Index < spokenResponse.Index;
    }

    private static AssistantPlanResponse BuildPlanResponse(SubscriptionReply reply)
    {
        List<DesktopAction> actions = (reply.Actions ?? [])
            .Select(ClaudeDesktopPlanningClient.MapAction)
            .OfType<DesktopAction>()
            .Where(action => !ClaudeDesktopPlanningClient.LooksLikeUnsafeBrowserScript(action.Url))
            .ToList();

        return new AssistantPlanResponse
        {
            SpokenResponse = BoardPointerReader.TakeOut(reply.SpokenResponse!, out _).Trim(),
            InterpretedUserGoal = reply.UnderstoodRequest ?? "",
            TargetResolutionConfidence = 0.9,
            NeedsConfirmation = reply.NeedsConfirmation,
            ConfirmationReason = reply.ConfirmationQuestion,
            PointInstruction = reply.PointInstruction,
            LookUpQuestion = reply.LookUp ?? "",
            // Code that went in wrong is easy to miss, and explaining it means pointing at it.
            NeedsAnotherLook = actions.Any(action => action.ActionType == DesktopActionType.write_code) || (reply.LookAgain && actions.Count > 0),
            ShouldIgnore = reply.Ignore && actions.Count == 0,
            NoteTitle = reply.Note?.Title ?? "",
            NoteContent = reply.Note?.Content ?? "",
            Board = BoardReplyReader.Read(reply.Board),
            Progress = ProgressReplyReader.Read(reply.Review, reply.Tasks, reply.Quiz, reply.Practice, reply.Guide),
            FactsToRemember = reply.Remember ?? [],
            FactsToForget = reply.Forget ?? [],
            Plan = new DesktopActionPlan { Actions = actions }
        };
    }

    private static List<string> FindJsonObjects(string text)
    {
        List<string> jsonObjects = [];
        int depth = 0;
        int objectStart = 0;
        bool isInsideString = false;

        for (int index = 0; index < text.Length; index += 1)
        {
            char character = text[index];
            if (isInsideString)
            {
                if (character == '\\')
                {
                    index += 1;
                }
                else if (character == '"')
                {
                    isInsideString = false;
                }
            }
            else if (character == '"' && depth > 0)
            {
                isInsideString = true;
            }
            else if (character == '{')
            {
                objectStart = depth == 0 ? index : objectStart;
                depth += 1;
            }
            else if (character == '}' && depth > 0)
            {
                depth -= 1;
                if (depth == 0)
                {
                    jsonObjects.Add(text[objectStart..(index + 1)]);
                }
            }
        }

        return jsonObjects;
    }

    private sealed class SubscriptionReply
    {
        public string? UnderstoodRequest { get; set; }
        public bool Ignore { get; set; }
        public bool LookAgain { get; set; }
        public bool NeedsConfirmation { get; set; }
        public string? LookUp { get; set; }
        public string? ConfirmationQuestion { get; set; }
        public List<ClaudeDesktopPlanningClient.ActionDto>? Actions { get; set; }
        public string? SpokenResponse { get; set; }
        public string? PointInstruction { get; set; }
        public ReplyNote? Note { get; set; }
        public JsonElement? Board { get; set; }
        public JsonElement? Quiz { get; set; }
        public JsonElement? Practice { get; set; }
        public JsonElement? Guide { get; set; }
        public JsonElement? Review { get; set; }
        public JsonElement? Tasks { get; set; }
        public List<string>? Remember { get; set; }
        public List<string>? Forget { get; set; }
    }

    private sealed class ReplyNote
    {
        public string? Title { get; set; }
        public string? Content { get; set; }
    }
}
