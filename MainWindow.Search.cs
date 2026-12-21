using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;

namespace BakasableNav;

/// <summary>
/// La « recherche Bakasable » : lignes sous la barre d'adresse (raccourcis, calculs), même chose sur la page
/// Nouvel onglet, et tes raccourcis dans la bulle des réglages. La logique est dans Core/Search.
/// </summary>
public partial class MainWindow
{
    // Messages échangés avec la page Nouvel onglet : « on tape ceci » et « ouvre la ligne n pour ce texte ».
    private const string AskMessage = "bakasable:ask:";
    private const string GoMessage = "bakasable:go:";

    private void InitSearch()
    {
        // La liste est une petite fenêtre à part : elle se ferme dès que la fenêtre bouge ou passe derrière.
        LocationChanged += (_, _) => CloseSuggestions();
        SizeChanged += (_, _) => CloseSuggestions();
        Deactivated += (_, _) => CloseSuggestions();
        RefreshShortcutList();
    }

    // =====================================================================
    // Barre d'adresse
    // =====================================================================

    private void UpdateSuggestions()
    {
        var items = AddressBox.IsKeyboardFocusWithin
            ? SmartSearch.Suggest(AddressBox.Text, _settings)
            : [];
        if (items.Count == 0)
        {
            CloseSuggestions();
            return;
        }
        SuggestionList.ItemsSource = items;
        SuggestionList.SelectedIndex = 0;
        SuggestionPanel.Width = AddressArea.ActualWidth;
        SuggestionPopup.IsOpen = true;
    }

    private void CloseSuggestions()
    {
        SuggestionPopup.IsOpen = false;
        SuggestionList.ItemsSource = null;
    }

    // Flèches haut et bas : on change de ligne sans quitter le champ.
    private void AddressBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!SuggestionPopup.IsOpen || e.Key is not (Key.Up or Key.Down)) return;
        int count = SuggestionList.Items.Count;
        SuggestionList.SelectedIndex = (SuggestionList.SelectedIndex + (e.Key == Key.Down ? 1 : count - 1)) % count;
        e.Handled = true;
    }

    private void Suggestion_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not SearchSuggestion suggestion) return;
        e.Handled = true;
        RunSuggestion(suggestion);
    }

    /// <summary>Touche Entrée dans la barre d'adresse.</summary>
    private void SubmitAddress()
    {
        if (SuggestionPopup.IsOpen && SuggestionList.SelectedItem is SearchSuggestion selected)
        {
            RunSuggestion(selected);
            return;
        }
        // Liste fermée (fenêtre déplacée entre-temps…) : on refait la même réponse.
        if (SmartSearch.Suggest(AddressBox.Text, _settings).FirstOrDefault() is { } first)
        {
            RunSuggestion(first);
            return;
        }
        CloseSuggestions();
        if (_active != null) OpenTyped(_active, AddressBox.Text);
        FocusPage();
    }

    /// <summary>Ouvre ce qui a été tapé : une adresse, ou une recherche.</summary>
    private void OpenTyped(BrowserTab tab, string text)
    {
        // Site tapé sans « https:// » qui ne marche qu'en HTTP : la barre « Ouvrir quand même » s'affichera.
        tab.PendingUpgradeFrom = AddressHelper.HttpFallback(text);
        var url = AddressHelper.ToUrl(text, _settings.SearchUrl) ?? NewTabUrl;
        if (!OpenUrl(tab, url)) OpenUrl(tab, AddressHelper.SearchFor(text, _settings.SearchUrl));
    }

    private void RunSuggestion(SearchSuggestion suggestion)
    {
        if (suggestion.Value is { } value)
        {
            // Calcul : le résultat reste dans la barre, sélectionné (Ctrl+C pour le copier).
            AddressBox.Text = value;
            FocusAddressBar();
        }
        else if (suggestion.Url is { } url)
        {
            GoFromAddressBar(url);
        }
    }

    private void GoFromAddressBar(string url)
    {
        CloseSuggestions();
        if (_active != null) OpenUrl(_active, url);
        FocusPage();
    }

    // =====================================================================
    // Page Nouvel onglet
    // =====================================================================

    // La page demande quoi afficher pendant qu'on tape, puis où aller : c'est le navigateur qui répond.
    private void OnNewTabMessage(BrowserTab tab, CoreWebView2 core, string text)
    {
        if (text.Length > 4000) return;

        if (text.StartsWith(AskMessage, StringComparison.Ordinal))
        {
            var query = text[AskMessage.Length..];
            var items = SmartSearch.Suggest(query, _settings).Select(s => new { title = s.Title, detail = s.Detail });
            core.PostWebMessageAsJson(JsonSerializer.Serialize(new { q = query, items }));
        }
        else if (text.StartsWith(GoMessage, StringComparison.Ordinal))
        {
            var rest = text[GoMessage.Length..];
            int colon = rest.IndexOf(':');
            if (colon < 0 || !int.TryParse(rest.AsSpan(0, colon), out int index)) return;

            var query = rest[(colon + 1)..];
            var items = SmartSearch.Suggest(query, _settings);
            var chosen = items.ElementAtOrDefault(index) ?? items.FirstOrDefault();
            if (chosen?.Value is { } value)
                core.PostWebMessageAsJson(JsonSerializer.Serialize(new { set = value }));
            else if (chosen?.Url is { } url)
                OpenUrl(tab, url);
            else
                OpenTyped(tab, query);
        }
    }

    // =====================================================================
    // Tes raccourcis (bulle des réglages)
    // =====================================================================

    private void RefreshShortcutList()
    {
        // Un des tiens prend le même mot : celui du navigateur ne sert plus, on ne le montre plus.
        BuiltInShortcutList.ItemsSource = SearchShortcut.BuiltIn
            .Where(b => !_settings.Shortcuts.Any(s => string.Equals(s.Key, b.Key, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        ShortcutList.ItemsSource = _settings.Shortcuts.ToList();
        ShortcutList.Visibility = _settings.Shortcuts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShortcutAdd_Click(object sender, RoutedEventArgs e) => AddShortcut();

    private void ShortcutBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        AddShortcut();
    }

    private void AddShortcut()
    {
        if (SearchShortcut.Create(ShortcutKeyBox.Text, ShortcutUrlBox.Text, out var error) is not { } shortcut)
        {
            ShortcutHint(error, warning: true);
            return;
        }
        // Même mot : le nouveau remplace l'ancien.
        _settings.Shortcuts.RemoveAll(s => string.Equals(s.Key, shortcut.Key, StringComparison.OrdinalIgnoreCase));
        _settings.Shortcuts.Add(shortcut);
        _settings.Save();
        RefreshShortcutList();
        ShortcutKeyBox.Clear();
        ShortcutUrlBox.Clear();
        ShortcutHint($"Ajouté : tape « {shortcut.Key} » puis ta recherche dans la barre.", warning: false);
    }

    private void ShortcutRemove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not SearchShortcut shortcut) return;
        _settings.Shortcuts.Remove(shortcut);
        _settings.Save();
        RefreshShortcutList();
    }

    private void ShortcutHint(string text, bool warning)
    {
        ShortcutHintText.Text = text;
        Paint(ShortcutHintText, warning ? "WarningBrush" : "SecondaryLabelBrush");
    }

    private void ResetShortcutForm()
    {
        ShortcutKeyBox.Clear();
        ShortcutUrlBox.Clear();
        ShortcutHint("Astuce : cherche « test » sur le site et colle l'adresse de la page, le raccourci cherchera directement dessus.", warning: false);
    }
}
