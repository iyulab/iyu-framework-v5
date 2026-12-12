using Iyu.Core.Entities;
using Iyu.Core.ValueObjects;
using Iyu.Data;
using Iyu.Data.ValueConverters;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Iyu.Tests.Data;

public class IyuValueConvertersTests
{
    private sealed class Contact : IyuEntity
    {
        public PhoneNumber Phone { get; set; }
        public EmailAddress Email { get; set; }
        public WebUrl Homepage { get; set; }
    }

    private sealed class ContactContext(DbContextOptions<ContactContext> options) : IyuDbContext(options)
    {
        public DbSet<Contact> Contacts => Set<Contact>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var contact = modelBuilder.Entity<Contact>();
            contact.Property(c => c.Phone).HasConversion(IyuValueConverters.Phone);
            contact.Property(c => c.Email).HasConversion(IyuValueConverters.Email);
            contact.Property(c => c.Homepage).HasConversion(IyuValueConverters.Url);
        }
    }

    private static ContactContext CreateContext(string name)
    {
        var options = new DbContextOptionsBuilder<ContactContext>()
            .UseInMemoryDatabase(name)
            .Options;
        return new ContactContext(options);
    }

    [Fact]
    public async Task VO_fields_round_trip_through_the_provider()
    {
        var id = Guid.NewGuid();
        using (var ctx = CreateContext(nameof(VO_fields_round_trip_through_the_provider)))
        {
            ctx.Contacts.Add(new Contact
            {
                Id = id,
                Phone = PhoneNumber.Parse("010-1234-5678"),
                Email = EmailAddress.Parse("User@Example.COM"),
                Homepage = WebUrl.Parse("https://example.com/")
            });
            await ctx.SaveChangesAsync();
        }

        using (var ctx = CreateContext(nameof(VO_fields_round_trip_through_the_provider)))
        {
            var loaded = await ctx.Contacts.SingleAsync(c => c.Id == id);
            Assert.Equal("010-1234-5678", loaded.Phone.Value);
            Assert.Equal("user@example.com", loaded.Email.Value);
            Assert.StartsWith("https://example.com/", loaded.Homepage.Value);
        }
    }

    [Fact]
    public void Converters_write_empty_string_for_default_struct()
    {
        var phoneWriter = IyuValueConverters.Phone.ConvertToProvider;
        Assert.Equal(string.Empty, phoneWriter(default(PhoneNumber)));

        var emailWriter = IyuValueConverters.Email.ConvertToProvider;
        Assert.Equal(string.Empty, emailWriter(default(EmailAddress)));

        var urlWriter = IyuValueConverters.Url.ConvertToProvider;
        Assert.Equal(string.Empty, urlWriter(default(WebUrl)));
    }

    [Fact]
    public void Converters_yield_default_on_invalid_legacy_data()
    {
        // ConvertFromProvider returns boxed struct; compare against default
        // typed-explicitly so inference doesn't resolve to null.
        Assert.Equal((object)default(PhoneNumber), IyuValueConverters.Phone.ConvertFromProvider("garbage"));
        Assert.Equal((object)default(EmailAddress), IyuValueConverters.Email.ConvertFromProvider("not-an-email"));
        Assert.Equal((object)default(WebUrl), IyuValueConverters.Url.ConvertFromProvider("ftp://example.com"));
    }

    [Fact]
    public void The_utc_converter_keeps_the_instant_and_drops_the_offset_both_ways()
    {
        var converter = new IyuValueConverters.UtcDateTimeOffsetConverter();
        var seoul = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.FromHours(9));

        var stored = (DateTimeOffset)converter.ConvertToProvider(seoul)!;
        var read = (DateTimeOffset)converter.ConvertFromProvider(seoul)!;

        Assert.Equal(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), stored);
        Assert.Equal(TimeSpan.Zero, stored.Offset);
        Assert.Equal(TimeSpan.Zero, read.Offset);
        Assert.Equal(seoul, read);
    }

    // The provider names are the providers' assembly names, the value DbContext.Database.ProviderName carries: a typo turns the
    // convention off without a sound, so they are pinned here — each against its real provider in the end-to-end runs.
    [Theory]
    [InlineData("Microsoft.EntityFrameworkCore.Sqlite", typeof(IyuValueConverters.SqliteDateTimeOffsetConverter))]
    [InlineData("Npgsql.EntityFrameworkCore.PostgreSQL", typeof(IyuValueConverters.UtcDateTimeOffsetConverter))]
    [InlineData("Microsoft.EntityFrameworkCore.SqlServer", null)]
    [InlineData("Microsoft.EntityFrameworkCore.InMemory", null)]
    [InlineData(null, null)]
    public void Each_provider_that_keeps_no_offset_gets_its_DateTimeOffset_converter(string? provider, Type? expected)
        => Assert.Equal(expected, IyuDbContext.DateTimeOffsetConverterFor(provider));

    [Fact]
    public void The_sqlite_provider_name_is_the_one_the_convention_matches()
    {
        using var context = new ContactContext(new DbContextOptionsBuilder<ContactContext>().UseSqlite("Data Source=:memory:").Options);
        Assert.Equal("Microsoft.EntityFrameworkCore.Sqlite", context.Database.ProviderName);
    }
}
