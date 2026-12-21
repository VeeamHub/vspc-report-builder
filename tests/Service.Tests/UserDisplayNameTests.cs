using ReportBuilder.Service.Api;
using Veeam.AC.Service.Users;
using Xunit;

namespace ReportBuilder.Service.Tests;

public class UserDisplayNameTests
{
    [Theory]
    [InlineData("SPC\\Administrator", "Jane", "Smith", "SPC\\Administrator")]
    [InlineData("", "Jane", "Smith", "Jane Smith")]
    [InlineData("", "", "Smith", "Smith")]
    [InlineData("", "", "", null)]
    public void DisplayName_PrefersTheLoginVspcShows(string name, string firstName, string lastName, string? expected) =>
        Assert.Equal(expected, PortalAdministratorFilter.DisplayName(new UserInfo { Name = name, FirstName = firstName, LastName = lastName }));
}
