// Copyright (c) 2023-2026 Kai Lawrence
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU Affero General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU Affero General Public License for more details.
//
// You should have received a copy of the GNU Affero General Public License
// along with this program.  If not, see <http://www.gnu.org/licenses/>.

using System.Security.Claims;
using Deeplex.Saverwalter.Model;
using Deeplex.Saverwalter.Model.Auth;
using Deeplex.Saverwalter.ModelTests;
using Deeplex.Saverwalter.WebAPI.Services;
using Deeplex.Saverwalter.WebAPI.Services.DbServices;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Deeplex.Saverwalter.WebAPI.Controllers.SelectionListController;
using static Deeplex.Saverwalter.WebAPI.Controllers.UmlageController;

namespace Deeplex.Saverwalter.WebAPI.Tests
{
    /// <summary>Anlegen und Ändern von Umlagen mit den echten Berechtigungsregeln.</summary>
    public class UmlageDbServiceBerechtigungTests
    {
        private sealed record Aufbau(
            SaverwalterContext Ctx,
            UmlageDbService Service,
            ClaimsPrincipal User,
            Umlagetyp Typ,
            Wohnung Eigene,
            Wohnung Zweite,
            Wohnung Fremde);

        private static Aufbau Erstelle()
        {
            var ctx = TestUtils.GetContext();
            var account = new UserAccount() { Username = "test", Name = "test", Role = UserRole.User };
            ctx.UserAccounts.Add(account);

            var typ = new Umlagetyp("Grundsteuer");
            ctx.Umlagetypen.Add(typ);

            Wohnung MakeWohnung(string bezeichnung)
            {
                var wohnung = new Wohnung(bezeichnung);
                ctx.Wohnungen.Add(wohnung);
                return wohnung;
            }
            var eigene = MakeWohnung("eigene");
            var zweite = MakeWohnung("zweite");
            var fremde = MakeWohnung("fremde");
            foreach (var wohnung in new[] { eigene, zweite })
            {
                ctx.VerwalterSet.Add(new Verwalter(VerwalterRolle.Vollmacht) { UserAccount = account, Wohnung = wohnung });
            }
            ctx.SaveChanges();

            var auth = new ServiceCollection()
                .AddLogging()
                .AddAuthorizationCore()
                .AddSingleton<IAuthorizationHandler, WohnungPermissionHandler>()
                .AddSingleton<IAuthorizationHandler, WohnungenPermissionHandler>()
                .AddSingleton<IAuthorizationHandler, UmlagePermissionHandler>()
                .BuildServiceProvider()
                .GetRequiredService<IAuthorizationService>();
            var user = new ClaimsPrincipal(new ClaimsIdentity(account.AssembleClaims(), "mock"));

            return new Aufbau(ctx, new UmlageDbService(ctx, auth), user, typ, eigene, zweite, fremde);
        }

        private static UmlageEntry MakeEntry(Aufbau a, params Wohnung[] wohnungen) => new()
        {
            Typ = new SelectionEntry(a.Typ.UmlagetypId, a.Typ.Bezeichnung),
            Schluessel = new SelectionEntry((int)Umlageschluessel.NachWohnflaeche, "n. WF"),
            SelectedWohnungen = wohnungen.Select(w => new SelectionEntry(w.WohnungId, w.Bezeichnung)).ToList()
        };

        private static Umlage MakeUmlage(Aufbau a, params Wohnung[] wohnungen)
        {
            var umlage = new Umlage { Typ = a.Typ };
            umlage.Versionen.Add(
                new UmlageVersion(new DateOnly(2020, 1, 1), Umlageschluessel.NachWohnflaeche) { Umlage = umlage });
            umlage.Wohnungen.AddRange(wohnungen);
            a.Ctx.Umlagen.Add(umlage);
            a.Ctx.SaveChanges();
            return umlage;
        }

        [Fact]
        public async Task PostErlaubtVollmachtAufAllenWohnungen()
        {
            var a = Erstelle();

            var result = await a.Service.Post(a.User, MakeEntry(a, a.Eigene, a.Zweite));

            result.Value.Should().NotBeNull();
            a.Ctx.Umlagen.Single().Wohnungen.Should().BeEquivalentTo([a.Eigene, a.Zweite]);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task PostVerbietetFremdeWohnung(bool gemischt)
        {
            var a = Erstelle();
            var entry = MakeEntry(a, gemischt ? [a.Eigene, a.Fremde] : [a.Fremde]);

            var result = await a.Service.Post(a.User, entry);

            result.Result.Should().BeOfType<ForbidResult>();
            a.Ctx.Umlagen.Should().BeEmpty();
        }

        [Fact]
        public async Task PostOhneWohnungenBleibtAdminsVorbehalten()
        {
            var a = Erstelle();

            var result = await a.Service.Post(a.User, MakeEntry(a));

            result.Result.Should().BeOfType<ForbidResult>();
        }

        [Fact]
        public async Task PutErlaubtWeitereEigeneWohnung()
        {
            var a = Erstelle();
            var umlage = MakeUmlage(a, a.Eigene);
            var entry = MakeEntry(a, a.Eigene, a.Zweite);
            entry.Id = umlage.UmlageId;

            var result = await a.Service.Put(a.User, umlage.UmlageId, entry);

            result.Value.Should().NotBeNull();
            umlage.Wohnungen.Should().BeEquivalentTo([a.Eigene, a.Zweite]);
        }

        [Fact]
        public async Task PutVerbietetNeueFremdeWohnung()
        {
            var a = Erstelle();
            var umlage = MakeUmlage(a, a.Eigene);
            var entry = MakeEntry(a, a.Eigene, a.Fremde);
            entry.Id = umlage.UmlageId;

            var result = await a.Service.Put(a.User, umlage.UmlageId, entry);

            result.Result.Should().BeOfType<ForbidResult>();
            umlage.Wohnungen.Should().BeEquivalentTo([a.Eigene]);
        }

        [Fact]
        public async Task PutErlaubtEntfernenEigenerWohnung()
        {
            var a = Erstelle();
            var umlage = MakeUmlage(a, a.Eigene, a.Fremde);
            var entry = MakeEntry(a, a.Fremde);
            entry.Id = umlage.UmlageId;

            var result = await a.Service.Put(a.User, umlage.UmlageId, entry);

            result.Value.Should().NotBeNull();
            umlage.Wohnungen.Should().BeEquivalentTo([a.Fremde]);
        }

        [Fact]
        public async Task PutVerbietetEntfernenFremderWohnung()
        {
            var a = Erstelle();
            var umlage = MakeUmlage(a, a.Eigene, a.Fremde);
            var entry = MakeEntry(a, a.Eigene);
            entry.Id = umlage.UmlageId;

            var result = await a.Service.Put(a.User, umlage.UmlageId, entry);

            result.Result.Should().BeOfType<ForbidResult>();
            umlage.Wohnungen.Should().BeEquivalentTo([a.Eigene, a.Fremde]);
        }

        [Fact]
        public async Task PutErlaubtGemeinsamVerwalteteUmlage()
        {
            var a = Erstelle();
            var umlage = MakeUmlage(a, a.Eigene, a.Fremde);
            var entry = MakeEntry(a, a.Eigene, a.Fremde);
            entry.Id = umlage.UmlageId;
            entry.Beschreibung = "geändert";

            var result = await a.Service.Put(a.User, umlage.UmlageId, entry);

            result.Value.Should().NotBeNull();
            umlage.Beschreibung.Should().Be("geändert");
        }
    }
}
