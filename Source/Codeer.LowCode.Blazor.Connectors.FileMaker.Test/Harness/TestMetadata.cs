namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness
{
    /// <summary>
    /// テスト用の $metadata (架空のファイル "Sales")。注釈の名前は実物で確かめていない (コネクターが拾う候補の形で書いてある)。
    /// </summary>
    public static class TestMetadata
    {
        public const string Edmx = """
            <?xml version="1.0" encoding="utf-8"?>
            <edmx:Edmx Version="4.0" xmlns:edmx="http://docs.oasis-open.org/odata/ns/edmx">
              <edmx:DataServices>
                <Schema Namespace="Sales" xmlns="http://docs.oasis-open.org/odata/ns/edm">
                  <EntityType Name="Customer">
                    <Key><PropertyRef Name="CustomerID" /></Key>
                    <Property Name="CustomerID" Type="Edm.String" Nullable="false" />
                    <Property Name="Name" Type="Edm.String" />
                    <Property Name="CreditLimit" Type="Edm.Decimal" />
                    <Property Name="IsActive" Type="Edm.Decimal" />
                    <Property Name="StartDate" Type="Edm.Date" />
                    <Property Name="OpenTime" Type="Edm.TimeOfDay" />
                    <Property Name="LastModified" Type="Edm.DateTimeOffset" />
                    <Property Name="RegionCode" Type="Edm.String" />
                    <Property Name="Deleted" Type="Edm.Decimal" />
                    <Property Name="Total" Type="Edm.Decimal">
                      <Annotation Term="com.filemaker.odata.Calculation" Bool="true" />
                    </Property>
                    <Property Name="Photo" Type="Edm.Stream" />
                    <Property Name="ROWID" Type="Edm.Decimal" />
                    <Property Name="ROWMODID" Type="Edm.Decimal" />
                    <Property Name="顧客 名" Type="Edm.String" />
                  </EntityType>
                  <EntityType Name="Region">
                    <Key><PropertyRef Name="RegionCode" /></Key>
                    <Property Name="RegionCode" Type="Edm.String" Nullable="false" />
                    <Property Name="RegionName" Type="Edm.String" />
                    <Property Name="CountryID" Type="Edm.String" />
                  </EntityType>
                  <EntityType Name="Country">
                    <Key><PropertyRef Name="CountryID" /></Key>
                    <Property Name="CountryID" Type="Edm.Int32" Nullable="false" />
                    <Property Name="CountryName" Type="Edm.String" />
                  </EntityType>
                  <EntityType Name="Log">
                    <Property Name="Message" Type="Edm.String" />
                  </EntityType>
                  <EntityType Name="OrderLine">
                    <Key><PropertyRef Name="OrderID" /><PropertyRef Name="LineNo" /></Key>
                    <Property Name="OrderID" Type="Edm.Int32" Nullable="false" />
                    <Property Name="LineNo" Type="Edm.Int32" Nullable="false" />
                    <Property Name="Product" Type="Edm.String" />
                  </EntityType>
                  <EntityContainer Name="Sales">
                    <EntitySet Name="Customer" EntityType="Sales.Customer" />
                    <EntitySet Name="Region" EntityType="Sales.Region" />
                    <EntitySet Name="Country" EntityType="Sales.Country" />
                    <EntitySet Name="Log" EntityType="Sales.Log" />
                    <EntitySet Name="OrderLine" EntityType="Sales.OrderLine" />
                  </EntityContainer>
                </Schema>
              </edmx:DataServices>
            </edmx:Edmx>
            """;
    }
}
