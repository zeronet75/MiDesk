// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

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

    [Fact]
    public void Merge_Keeps_Book_When_Missing()
    {
        var existing = new List<Contact> { new() { Id = "1", Book = "Trabajo" } };
        var imported = new List<Contact> { new() { Id = "1", Book = "Personal" } };

        var merged = AddressBookService.Merge(existing, imported);

        Assert.Equal("Trabajo", merged.Single().Book);
    }

    [Fact]
    public void Books_Lists_Distinct_Names_With_Personal_Default()
    {
        var contacts = new List<Contact>
        {
            new() { Id = "1", Book = "" },
            new() { Id = "2", Book = "Trabajo" },
            new() { Id = "3", Book = "trabajo" }
        };

        var books = AddressBookService.Books(contacts);

        Assert.Equal(new List<string> { "Personal", "Trabajo" }, books);
    }

    [Fact]
    public void TagPaths_Expands_Hierarchy()
    {
        var contacts = new List<Contact>
        {
            new() { Id = "1", Tags = "Trabajo/Clientes/VIP, Urgente" }
        };

        var paths = AddressBookService.TagPaths(contacts);

        Assert.Equal(new List<string> { "Trabajo", "Trabajo/Clientes", "Trabajo/Clientes/VIP", "Urgente" }, paths);
    }

    [Fact]
    public void Filter_Combines_Book_Tag_And_Query()
    {
        var contacts = new List<Contact>
        {
            new() { Id = "111111", Name = "Ana", Book = "Trabajo", Tags = "Trabajo/Clientes" },
            new() { Id = "222222", Name = "Luis", Book = "Trabajo", Tags = "Trabajo/Proveedores" },
            new() { Id = "333333", Name = "Ana", Book = "Personal", Tags = "Familia" }
        };

        var byBook = AddressBookService.Filter(contacts, "Trabajo", null).ToList();
        Assert.Equal(2, byBook.Count);

        var byTag = AddressBookService.Filter(contacts, null, null, "Trabajo").ToList();
        Assert.Equal(2, byTag.Count);

        var byChild = AddressBookService.Filter(contacts, null, null, "Trabajo/Clientes").ToList();
        Assert.Single(byChild);
        Assert.Equal("111111", byChild[0].Id);

        var byQuery = AddressBookService.Filter(contacts, "Personal", "ana").ToList();
        Assert.Single(byQuery);
        Assert.Equal("333333", byQuery[0].Id);
    }
}
