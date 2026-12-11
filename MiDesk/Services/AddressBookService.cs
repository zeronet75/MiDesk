namespace MiDesk.Services;

public static class AddressBookService
{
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
            if (string.IsNullOrWhiteSpace(current.Mac) && !string.IsNullOrWhiteSpace(contact.Mac))
                current.Mac = contact.Mac;
            if (string.IsNullOrWhiteSpace(current.Tags) && !string.IsNullOrWhiteSpace(contact.Tags))
                current.Tags = contact.Tags;
            current.Favorite |= contact.Favorite;
        }

        return map.Values.ToList();
    }
}
