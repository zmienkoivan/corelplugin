<?xml version="1.0" encoding="utf-8"?>
<xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform" xmlns:frmwrk="Corel Framework Data">
  <xsl:output method="xml" encoding="UTF-8" indent="yes"/>
  <frmwrk:uiconfig>
    <frmwrk:applicationInfo userConfiguration="true"/>
    <frmwrk:compositeNode xPath="/uiConfig/commandBars/commandBarData[@guid='3eaa9bbe-28fd-4672-9128-02974ee96332']"/>
  </frmwrk:uiconfig>
  <xsl:template match="node()|@*"><xsl:copy><xsl:apply-templates select="node()|@*"/></xsl:copy></xsl:template>
  <xsl:template match="commandBarData[@guid='3eaa9bbe-28fd-4672-9128-02974ee96332']/menu"><xsl:copy>
    <xsl:apply-templates select="node()|@*"/>
    <xsl:if test="not(item[@guidRef='3bf26f84-ebd0-41f0-b111-cad771c782f4'])"><item guidRef="3bf26f84-ebd0-41f0-b111-cad771c782f4"/></xsl:if>
  </xsl:copy></xsl:template>
</xsl:stylesheet>
