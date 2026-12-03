<?xml version="1.0" encoding="utf-8"?>
<xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform" xmlns:frmwrk="Corel Framework Data">
  <xsl:output method="xml" encoding="UTF-8" indent="yes"/>
  <frmwrk:uiconfig><frmwrk:applicationInfo userConfiguration="true"/></frmwrk:uiconfig>
  <xsl:template match="node()|@*"><xsl:copy><xsl:apply-templates select="node()|@*"/></xsl:copy></xsl:template>
  <xsl:template match="uiConfig/items"><xsl:copy>
    <xsl:apply-templates select="node()|@*"/>
    <itemData guid="3bf26f84-ebd0-41f0-b111-cad771c782f4" type="checkButton"
      check="*Docker('43bd0afd-f0dd-4135-ae2d-7a17c977b91e')" userCaption="Холст лекал" enable="true"/>
    <itemData guid="23a4bc97-8248-4ed1-bf62-36ed69fc31bf" type="wpfhost"
      hostedType="Addons\VanyaApparelCanvas\Vanya.Apparel.Launcher.dll,Vanya.Apparel.CanvasLauncher" enable="true"/>
  </xsl:copy></xsl:template>
  <xsl:template match="uiConfig/dockers"><xsl:copy>
    <xsl:apply-templates select="node()|@*"/>
    <dockerData guid="43bd0afd-f0dd-4135-ae2d-7a17c977b91e" userCaption="Холст лекал" wantReturn="true" focusStyle="noThrow">
      <container><item dock="fill" margin="0,0,0,0" guidRef="23a4bc97-8248-4ed1-bf62-36ed69fc31bf"/></container>
    </dockerData>
  </xsl:copy></xsl:template>
</xsl:stylesheet>
