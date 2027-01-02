using System.Text;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models.Progress;

namespace Tansy.Windows.Services.Progress;

// What to quiz the user on, and when. Each right answer makes the gap longer, because remembering
// something just before it would be forgotten is what makes it stick.
public sealed class ReviewList
{
    private static readonly int[] DaysBetweenReviews = [3, 7, 16, 35];
    private const int MaximumDescribedItems = 8;

    private readonly JsonListFile<ReviewItem> file;
    private readonly object itemsLock = new();
    private List<ReviewItem> items;

    public event Action? Changed;

    public ReviewList(string directoryPath)
    {
        file = new JsonListFile<ReviewItem>(directoryPath, "reviews.json");
        items = file.Load();
    }

    public IReadOnlyList<ReviewItem> Items
    {
        get
        {
            lock (itemsLock)
            {
                return items.OrderBy(item => item.DueOn).ToList();
            }
        }
    }

    public void Apply(ProgressChanges changes)
    {
        if (changes.ReviewItemsToAdd.Count + changes.ReviewAnswers.Count + changes.ReviewIdsToRemove.Count == 0 && !changes.HasOfferedReview)
        {
            return;
        }

        Change(current =>
        {
            List<ReviewItem> updated = current.Where(item => !changes.ReviewIdsToRemove.Contains(item.Id)).ToList();
            foreach (ReviewAnswer answer in changes.ReviewAnswers)
            {
                int index = updated.FindIndex(item => item.Id == answer.Id);
                if (index < 0)
                {
                    continue;
                }
                if (Reschedule(updated[index], answer.WasCorrect) is { } rescheduled)
                {
                    updated[index] = rescheduled;
                }
                else
                {
                    updated.RemoveAt(index);
                }
            }

            if (changes.HasOfferedReview)
            {
                updated = updated.Select(item => item.DueOn <= DateTime.Today ? item with { OfferedOn = DateTime.Today } : item).ToList();
            }

            foreach (NewReviewItem newItem in changes.ReviewItemsToAdd)
            {
                // Getting stuck on the same thing again means asking about it sooner, not twice.
                updated.RemoveAll(item => string.Equals(item.Question, newItem.Question, StringComparison.OrdinalIgnoreCase));
                updated.Add(new ReviewItem
                {
                    Id = ChooseId(updated),
                    Topic = newItem.Topic,
                    Question = newItem.Question,
                    Answer = newItem.Answer,
                    DueOn = DateTime.Today.AddDays(Math.Clamp(newItem.InDays ?? DaysBetweenReviews[0], 0, 120))
                });
            }
            return updated;
        });
    }

    public void Remove(string id) => Change(current => current.Where(item => item.Id != id).ToList());

    public void Clear() => Change(_ => []);

    // Null once it has been remembered often enough.
    private static ReviewItem? Reschedule(ReviewItem item, bool wasCorrect)
    {
        if (!wasCorrect)
        {
            return item with { CorrectCount = 0, DueOn = DateTime.Today.AddDays(1), OfferedOn = null };
        }

        int correctCount = item.CorrectCount + 1;
        return correctCount >= DaysBetweenReviews.Length
            ? null
            : item with { CorrectCount = correctCount, DueOn = DateTime.Today.AddDays(DaysBetweenReviews[correctCount]), OfferedOn = null };
    }

    public string Describe()
    {
        IReadOnlyList<ReviewItem> allItems = Items;
        if (allItems.Count == 0)
        {
            return "";
        }

        List<ReviewItem> dueItems = allItems.Where(item => item.DueOn <= DateTime.Today).ToList();
        StringBuilder description = new();
        if (dueItems.Count > 0)
        {
            bool wasOffered = dueItems.Any(item => item.OfferedOn == DateTime.Today);
            description.AppendLine($"{dueItems.Count} due now. {(wasOffered ? "You have already offered these today." : "You have not offered these today.")}");
        }
        foreach (ReviewItem item in allItems.Take(MaximumDescribedItems))
        {
            string due = item.DueOn <= DateTime.Today ? "due now" : $"due {item.DueOn:dddd d MMMM}";
            description.AppendLine($"- {item.Id} ({due}, added {item.AddedOn:d MMMM}) {item.Topic}. Question: {item.Question} Answer: {item.Answer}");
        }
        if (allItems.Count > MaximumDescribedItems)
        {
            description.AppendLine($"and {allItems.Count - MaximumDescribedItems} more");
        }
        return description.ToString();
    }

    private static string ChooseId(List<ReviewItem> items)
    {
        int number = 1;
        while (items.Any(item => item.Id == $"r{number}"))
        {
            number += 1;
        }
        return $"r{number}";
    }

    private void Change(Func<List<ReviewItem>, List<ReviewItem>> change)
    {
        lock (itemsLock)
        {
            items = change(items);
            file.Save(items);
        }
        Changed?.Invoke();
    }
}
