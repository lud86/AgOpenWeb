// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.IO;
using System.Linq;
using System.Text.Json;
using AgOpenWeb.Services.Isobus;

namespace AgOpenWeb.Services.Tests.Isobus;

/// <summary>The joystick assignments kept from one day to the next (lud86 fork).</summary>
[TestFixture]
public class AuxMemoryTests
{
    private static JsonElement Aux(bool isThere, string assigned = "", bool learns = false) => JsonDocument.Parse(
        "{\"type\":\"aux\",\"learn\":" + (learns ? "true" : "false") + ",\"units\":[{\"name\":\"00000000000000B2\",\"ready\":" + (isThere ? "true" : "false")
        + ",\"inputs\":[{\"o\":30,\"kind\":2}]}],\"functions\":[{\"ws\":\"A000000000000001\",\"o\":10,\"kind\":2}],\"assigned\":[" + assigned + "]}").RootElement;

    [Test]
    public void An_assignment_is_given_back_when_both_are_there_and_the_implement_keeps_none()
    {
        var file = Path.GetTempFileName();
        try
        {
            Assert.That(new AuxMemory(file).Set(0xA000000000000001, 10, 0xB2, 30), Is.True);
            var memory = new AuxMemory(file);
            Assert.That(memory.Items.Single().Input, Is.EqualTo(30));
            Assert.That(memory.Due(null, 0), Is.Empty);
            Assert.That(memory.Due(Aux(false), 1000), Is.Empty);
            Assert.That(memory.Due(Aux(true), 2000), Is.Empty, "the implement may ask for its own first");
            Assert.That(memory.Due(Aux(true, learns: true), 6000), Is.Empty);
            Assert.That(memory.Due(Aux(true, "{\"ws\":\"A000000000000001\",\"o\":10,\"unit\":\"00000000000000B2\",\"i\":31,\"state\":\"ok\"}"), 6000), Is.Empty, "its own stays");
            Assert.That(memory.Due(Aux(true), 6000), Has.Count.EqualTo(1));
            Assert.That(memory.Due(Aux(true), 7000), Is.Empty);
            Assert.That(memory.Due(Aux(true), 17000), Has.Count.EqualTo(1), "again after 10 s");
            memory.Set(0xA000000000000001, 10, 0, 0);
            Assert.That(new AuxMemory(file).Items, Is.Empty);
        }
        finally { File.Delete(file); }
    }
}
