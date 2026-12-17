// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

namespace MiDesk.Services;

public static class AddressBookService
{
    public static List<string> Books(IEnumerable<Contact> contacts) =>
        contacts.Select(contact => string.IsNullOrWhiteSpace(contact.Book) ? "Personal" : contact.Book)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(book => book, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>Rutas de etiqueta jerárquicas («Trabajo/Clientes/VIP» produce sus tres niveles).</summary>
    public static List<string> TagPaths(IEnumerable<Contact> contacts)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var contact in contacts)
        {
            foreach (var path in SplitTags(contact.Tags))
            {
                var current = "";
                foreach (var segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
                {
                    current = current.Length == 0 ? segment.Trim() : current + "/" + segment.Trim();
                    if (current.Length > 0) paths.Add(current);
                }
            }
        }

        return paths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static IEnumerable<Contact> Filter(
        IEnumerable<Contact> contacts, string? book, string? query, string? tag = null)
    {
        var text = query?.Trim();
        return contacts.Where(contact =>
        {
            var contactBook = string.IsNullOrWhiteSpace(contact.Book) ? "Personal" : contact.Book;
            if (!string.IsNullOrEmpty(book) && book != "Todas" &&
                !string.Equals(contactBook, book, StringComparison.OrdinalIgnoreCase))
                return false;

            if (!string.IsNullOrEmpty(tag) && tag != "Todas" &&
                !SplitTags(contact.Tags).Any(path => MatchesTag(path, tag)))
                return false;

            if (string.IsNullOrEmpty(text)) return true;

            return contact.Display.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                   contact.Id.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                   contact.Alias.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                   contact.Tags.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                   contactBook.Contains(text, StringComparison.OrdinalIgnoreCase);
        });
    }

    private static IEnumerable<string> SplitTags(string tags) =>
        tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(tag => tag.Length > 0);

    /// <summary>Coincide con la etiqueta exacta o con cualquiera de sus descendientes jerárquicos.</summary>
    private static bool MatchesTag(string path, string tag) =>
        path.Equals(tag, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(tag + "/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Fusiona contactos por ID, conservando los datos existentes y completando huecos.</summary>
    public static List<Contact> Merge(IEnumerable<Contact> existing, IEnumerable<Contact> imported)
    {
        var map = new Dictionary<string, Contact>();
        foreach (var contact in existing)
        {
            if (!string.IsNullOrWhiteSpace(contact.Id)) map[contact.Id] = contact;
        }

        foreach (var contact in imported)
        {
            if (string.IsNullOrWhiteSpace(contact.Id)) continue;
            if (!map.TryGetValue(contact.Id, out var current))
            {
                map[contact.Id] = contact;
                continue;
            }

            if (string.IsNullOrWhiteSpace(current.Name) && !string.IsNullOrWhiteSpace(contact.Name))
                current.Name = contact.Name;
            if (string.IsNullOrWhiteSpace(current.Alias) && !string.IsNullOrWhiteSpace(contact.Alias))
                current.Alias = contact.Alias;
            if (string.IsNullOrWhiteSpace(current.Book) && !string.IsNullOrWhiteSpace(contact.Book))
                current.Book = contact.Book;
            if (string.IsNullOrWhiteSpace(current.Mac) && !string.IsNullOrWhiteSpace(contact.Mac))
                current.Mac = contact.Mac;
            if (string.IsNullOrWhiteSpace(current.Tags) && !string.IsNullOrWhiteSpace(contact.Tags))
                current.Tags = contact.Tags;
            current.Favorite |= contact.Favorite;
        }

        return map.Values.ToList();
    }
}
