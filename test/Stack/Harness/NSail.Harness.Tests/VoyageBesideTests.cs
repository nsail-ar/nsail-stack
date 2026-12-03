// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Jobs;

namespace NSail.Harness.Tests;

// A voyage in another repository is handed the default one's checkout and a folder to pack into,
// so its change is proved against the default repository's tests before it is offered.
public class VoyageBesideTests
{
    [Fact]
    public void AVoyageElsewhereGetsTheHomeCheckoutAndAnEmptyFeed()
    {
        var voyage = Directory.CreateTempSubdirectory("voyage-").FullName;
        try
        {
            var env = new Dictionary<string, string>();

            DevJob.Beside(env, "/slots/slot-3/home", voyage);

            Assert.Equal("/slots/slot-3/home", env["HARNESS_HOME_CHECKOUT"]);
            Assert.Equal(Path.Combine(voyage, "feed"), env["HARNESS_LOCAL_FEED"]);
            Assert.True(Directory.Exists(env["HARNESS_LOCAL_FEED"]));
        }
        finally
        {
            Directory.Delete(voyage, true);
        }
    }
}
