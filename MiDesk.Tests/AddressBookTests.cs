using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class AddressBookTests
{
    [Fact]
    public void Merge_Updates_Existing_And_Adds_New()
    {
        var existing = new List<Contact>
        {
            new() { Id = "1", Name = "", Alias = "a" },
            new() { Id = "2", Name = "dos" }
        };

        var imported = new List<Contact>
        {
            new() { Id = "1", Name = "uno", Mac = "AABB" },
            new() { Id = "2", Favorite = true },
            new() { Id = "3", Name = "tres" }
        };

        var merged = AddressBookService.Merge(existing, imported);

        Assert.Equal(3, merged.Count);
        Assert.Equal("uno", merged.Single(contact => contact.Id == "1").Name);
        Assert.Equal("AABB", merged.Single(contact => contact.Id == "1").Mac);
        Assert.Equal("dos", merged.Single(contact => contact.Id == "2").Name);
        Assert.True(merged.Single(contact => contact.Id == "2").Favorite);
        Assert.Equal("tres", merged.Single(contact => contact.Id == "3").Name);
    }
}
