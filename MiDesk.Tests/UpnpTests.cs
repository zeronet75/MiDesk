// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Xml.Linq;
using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class UpnpTests
{
    [Fact]
    public void FindService_Resolves_WanIpConnection_ControlUrl()
    {
        var document = XDocument.Parse("""
            <root>
              <device>
                <serviceList>
                  <service>
                    <serviceType>urn:schemas-upnp-org:service:WANIPConnection:1</serviceType>
                    <controlURL>/ctl/IPConn</controlURL>
                  </service>
                </serviceList>
              </device>
            </root>
            """);

        var service = UpnpPortMapper.FindService(document, new Uri("http://192.168.1.1:5000/rootDesc.xml"));

        Assert.NotNull(service);
        Assert.Equal("urn:schemas-upnp-org:service:WANIPConnection:1", service.ServiceType);
        Assert.Equal("http://192.168.1.1:5000/ctl/IPConn", service.ControlUri.ToString());
    }

    [Fact]
    public void FindService_Returns_Null_Without_Wan_Service()
    {
        var document = XDocument.Parse("<root><device><serviceList /></device></root>");
        Assert.Null(UpnpPortMapper.FindService(document, new Uri("http://192.168.1.1/root.xml")));
    }

    [Fact]
    public async Task TryMap_Rejects_Invalid_Port_Without_Network()
    {
        Assert.Null(await UpnpPortMapper.TryMapAsync(0, "192.168.1.10"));
        Assert.Null(await UpnpPortMapper.TryMapAsync(70000, "192.168.1.10"));
    }
}
