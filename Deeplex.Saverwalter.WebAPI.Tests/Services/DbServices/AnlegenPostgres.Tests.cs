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
using Deeplex.Saverwalter.WebAPI.Services.DbServices;
using Deeplex.Saverwalter.WebAPI.Tests.Buchungen;
using FakeItEasy;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Xunit;
using static Deeplex.Saverwalter.WebAPI.Controllers.GarageController;
using static Deeplex.Saverwalter.WebAPI.Controllers.SelectionListController;
using static Deeplex.Saverwalter.WebAPI.Controllers.UmlageController;
using static Deeplex.Saverwalter.WebAPI.Controllers.WohnungController;

namespace Deeplex.Saverwalter.WebAPI.Tests
{
    /// <summary>Pflichtbeziehungen prüft nur eine echte Datenbank, nicht die im Speicher.</summary>
    public sealed class AnlegenPostgresTests
    {
        [PostgresFact]
        public async Task PostLegtUmlageMitBuchungskontenAn()
        {
            var db = new PostgresDatabase();
            await db.InitializeAsync();
            try
            {
                int typId;
                await using (var ctx = db.NeuerKontext())
                {
                    var typ = new Umlagetyp("Grundsteuer");
                    ctx.Umlagetypen.Add(typ);
                    await ctx.SaveChangesAsync();
                    typId = typ.UmlagetypId;
                }

                var user = A.Fake<ClaimsPrincipal>();
                var auth = A.Fake<IAuthorizationService>();
                A.CallTo(() => auth.AuthorizeAsync(user, A<object>._, A<IEnumerable<IAuthorizationRequirement>>._))
                    .Returns(Task.FromResult(AuthorizationResult.Success()));

                await using (var ctx = db.NeuerKontext())
                {
                    var result = await new UmlageDbService(ctx, auth).Post(user, new UmlageEntry
                    {
                        Typ = new SelectionEntry(typId, "Grundsteuer"),
                        Schluessel = new SelectionEntry((int)Umlageschluessel.NachWohnflaeche, "n. WF"),
                    });

                    result.Value.Should().NotBeNull();
                }

                await using (var ctx = db.NeuerKontext())
                {
                    var umlage = ctx.Umlagen.Single();
                    umlage.NkVerrechnungsKonto.Bezeichnung.Should().Be("NK-Verrechnung Grundsteuer");
                    umlage.NkVerrechnungsKonto.Kontotyp.Should().Be(BuchungskontoTyp.Passiv);
                    umlage.ZahlungsKonto.Bezeichnung.Should().Be("NK-Zahlung Grundsteuer");
                    umlage.ZahlungsKonto.Kontotyp.Should().Be(BuchungskontoTyp.Aktiv);
                    umlage.NkVerrechnungsKonto.Kontonummer.Should().Be($"U{umlage.UmlageId:D5}-NR");
                    umlage.ZahlungsKonto.Kontonummer.Should().Be($"U{umlage.UmlageId:D5}-ZK");
                }
            }
            finally
            {
                await db.DisposeAsync();
            }
        }

        [PostgresFact]
        public async Task PostLegtWohnungMitBuchungskontenAn()
        {
            var db = new PostgresDatabase();
            await db.InitializeAsync();
            try
            {
                var user = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())], "mock"));
                var auth = A.Fake<IAuthorizationService>();

                await using (var ctx = db.NeuerKontext())
                {
                    var result = await new WohnungDbService(ctx, auth).Post(user, new WohnungEntry
                    {
                        Bezeichnung = "EG links",
                        Wohnflaeche = 60,
                        Nutzflaeche = 70,
                        Miteigentumsanteile = 100,
                        Einheiten = 1,
                    });

                    result.Value.Should().NotBeNull();
                    result.Value!.Id.Should().BePositive();
                }

                await using (var ctx = db.NeuerKontext())
                {
                    var wohnung = ctx.Wohnungen.Single();
                    wohnung.MietErtragskonto.Kontotyp.Should().Be(BuchungskontoTyp.Ertrag);
                    wohnung.AufwandsKonto.Kontotyp.Should().Be(BuchungskontoTyp.Aufwand);
                    wohnung.MietErtragskonto.Kontonummer.Should().Be($"W{wohnung.WohnungId:D5}-M");
                    wohnung.AufwandsKonto.Kontonummer.Should().Be($"W{wohnung.WohnungId:D5}-E");
                }
            }
            finally
            {
                await db.DisposeAsync();
            }
        }

        [PostgresFact]
        public async Task PostNummeriertGaragenkontoNachGarage()
        {
            var db = new PostgresDatabase();
            await db.InitializeAsync();
            try
            {
                int besitzerId;
                await using (var ctx = db.NeuerKontext())
                {
                    var besitzer = new Kontakt("Muster", Rechtsform.gmbh);
                    ctx.Kontakte.Add(besitzer);
                    await ctx.SaveChangesAsync();
                    besitzerId = besitzer.KontaktId;
                }

                var user = A.Fake<ClaimsPrincipal>();
                var auth = A.Fake<IAuthorizationService>();
                foreach (var kennung in new[] { "G1", "G2" })
                {
                    await using var ctx = db.NeuerKontext();
                    var result = await new GarageDbService(ctx, auth).Post(user, new GarageEntry
                    {
                        Kennung = kennung,
                        Besitzer = new SelectionEntry(besitzerId, "Muster"),
                    });

                    result.Value.Should().NotBeNull();
                }

                await using (var ctx = db.NeuerKontext())
                {
                    var garagen = ctx.Garagen.ToList();
                    garagen.Should().HaveCount(2).And.OnlyContain(
                        g => g.Ertragskonto.Kontonummer == $"G{g.GarageId:D5}-EK");
                }
            }
            finally
            {
                await db.DisposeAsync();
            }
        }
    }
}
