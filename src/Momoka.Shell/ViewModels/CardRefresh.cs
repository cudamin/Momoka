using Momoka.Emby;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.ViewModels;

/// <summary>Reuses matching cards and updates the bound collection in place.</summary>
internal static class CardRefresh
{
    internal static void Apply(IList<CardItem> cards, Action<int, int> move,
        IEnumerable<EmbyItem> items, Func<EmbyItem, CardItem> createCard, bool keepNavigationCards = false)
    {
        var existing = cards.ToList();
        var reused = new HashSet<CardItem>();
        var selected = new List<CardItem>(existing.Count);
        foreach (var item in items)
        {
            CardItem? match = null;
            foreach (var card in existing)
            {
                if (keepNavigationCards && card.IsNavigation) continue;
                if (reused.Contains(card) || !ItemFingerprint.Same(card.Item, item)) continue;
                reused.Add(card);
                match = card;
                break;
            }
            selected.Add(match ?? createCard(item));
        }

        // A shelf owns its local destinations separately from the server's list.
        if (keepNavigationCards) selected.AddRange(existing.Where(card => card.IsNavigation));

        foreach (var card in existing)
            if (!reused.Contains(card) && !selected.Contains(card)) card.AbandonPoster();

        // Shelves notify WinUI with Remove/Add during a move; the library sends a single Move.
        for (var index = 0; index < selected.Count; index++)
        {
            var card = selected[index];
            var current = cards.IndexOf(card);
            if (current < 0) cards.Insert(index, card);
            else if (current != index) move(current, index);
        }

        while (cards.Count > selected.Count)
        {
            var last = cards[cards.Count - 1];
            cards.RemoveAt(cards.Count - 1);
            if (!selected.Contains(last)) last.AbandonPoster();
        }
    }
}
