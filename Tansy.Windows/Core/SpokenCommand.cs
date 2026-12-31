using System.Text.RegularExpressions;

namespace Tansy.Windows.Core;

// The few things said to Tansy about the conversation itself. They work at once and without the
// assistant's help, because "stop" has to be instant.
internal static class SpokenCommand
{
    private static readonly Regex StopPattern = new(
        @"^(stop( it| that| talking| listening| speaking)?|cancel( it| that)?|never ?mind|forget (it|that)|(be )?quiet|shut up|shush|(thats )?enough|thats (all|it)( for now)?|nothing|go away|goodbye|good night|bye( bye)?|see you( later)?)$",
        RegexOptions.Compiled);

    private static readonly Regex LeaveConversationPattern = new(
        @"^(\w+ ){0,3}(exit|leave|end|stop|quit|finish|close|turn off|get out of) (the |this |our )?(conversation|chat)( mode)?$",
        RegexOptions.Compiled);

    private static readonly Regex EnterConversationPattern = new(
        @"^(?!what|how|why|is |are |does ).*\bconversation mode\b(?<topic>.*)$|^(lets|can we|could we|i want to|i would like to|id like to) (just )?(talk|chat|have a (little )?(chat|talk|conversation))\b(?<topic>.*)$",
        RegexOptions.Compiled);

    private static readonly Regex NoTopicPattern = new(
        @"^( (with you|to you|together|for a (bit|while|minute)|again|mode))*$",
        RegexOptions.Compiled);

    public static bool IsStop(string transcript)
    {
        string text = Simplify(transcript);
        return StopPattern.IsMatch(text) || LeaveConversationPattern.IsMatch(text);
    }

    // "Stop" can also mean the music, unlike "never mind".
    public static bool IsPlainStop(string transcript) => Simplify(transcript) == "stop";

    // "Let's talk about photosynthesis" opens a conversation and already has a topic to answer.
    public static bool EntersConversation(string transcript, out bool hasTopic)
    {
        string text = Simplify(transcript);
        Match match = EnterConversationPattern.Match(text);
        hasTopic = match.Success && !NoTopicPattern.IsMatch(match.Groups["topic"].Value);
        return match.Success && !LeaveConversationPattern.IsMatch(text);
    }

    private static string Simplify(string transcript)
    {
        string text = Regex.Replace(transcript.ToLowerInvariant(), @"['’]", "");
        text = Regex.Replace(text, @"[^\w]+", " ").Trim();
        text = Regex.Replace(text, @"^((a|uh|um|ok|okay|please|thanks|thank you|no|right|alright|just|and|oh) )+", "");
        return Regex.Replace(text, @"( (please|now|thanks|thank you|then))+$", "");
    }
}
