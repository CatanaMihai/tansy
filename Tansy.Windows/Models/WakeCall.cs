namespace Tansy.Windows.Models;

// Where the wake word was heard, as microphone positions. What follows it is part of the request.
public sealed record WakeCall(string WakeWord, long Start, long End);
