// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using NSail.Localization;

namespace NSail.BaseServices.WebApp.Tests;

public sealed class HouseCultureTests
{
    [Theory]
    [InlineData("es", "05/03/2027 18:30")]
    [InlineData("en", "03/05/2027 18:30")]
    public async Task A_request_runs_in_the_house_culture_of_its_negotiated_language(string language, string printed)
    {
        // Production for ProblemDocumentHost's reason: Development validates a container this
        // suite does not compose.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Production,
        });

        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Language:Base"] = "en",
            ["Language:Default"] = language,
        });
        builder.AddBaseWebApp();

        await using var app = builder.Build();

        app.UseRequestLanguage();
        app.UseHouseCulture();

        app.MapGet("/culture", () =>
        {
            var house = HouseCulture.For(language);

            return string.Join(
                '|',
                ReferenceEquals(house, CultureInfo.CurrentCulture),
                ReferenceEquals(house, CultureInfo.CurrentUICulture),
                new DateTime(2027, 3, 5, 18, 30, 0).ToString("g", CultureInfo.CurrentCulture));
        });

        await app.StartAsync();

        using var client = app.GetTestClient();

        Assert.Equal($"True|True|{printed}", await client.GetStringAsync("/culture"));

        await app.StopAsync();
    }
}
