"""Portable structural checks; this is not a substitute for a Windows WPF build."""
from pathlib import Path
import json, re, xml.etree.ElementTree as ET
root=Path(__file__).resolve().parents[1]
src=root/'src'
xmls=list(src.rglob('*.xaml'))+list(src.rglob('*.csproj'))+[root/'Directory.Build.props']
for p in xmls: ET.parse(p)
for p in src.rglob('*.json'): json.loads(p.read_text(encoding='utf-8-sig'))
cat=(src/'MovieManager.Themes/Services/ThemeCatalog.cs').read_text(encoding='utf-8-sig')
themes=re.findall(r'new\("([^\"]+)", "[^\"]+", "(Themes/[^\"]+)"',cat)
assert len(themes)==100 and len(set(x[0] for x in themes))==100
for _,file in themes:assert (src/'MovieManager.Themes'/file).is_file(),file
layouts=(src/'MovieManager.Modules.Settings/Services/LibraryLayouts.cs').read_text()
for name,body in re.findall(r'IReadOnlyList<Layout> (Movies|People).*?new Layout\[\] \{(.*?)\n    \};',layouts,re.S):
 ids=re.findall(r'new\("([^\"]+)"',body);assert len(ids)==50 and len(set(ids))==50,(name,len(ids));print(name,len(ids))
card_themes=re.search(r'CardThemes.*?new string\[\] \{(.*?)\}',layouts,re.S)
assert card_themes is not None
assert len(re.findall(r'"[^"]+"',card_themes.group(1)))==30
adv=(src/'MovieManager.Themes/Services/AdvancedAppearance.cs').read_text()
groups=re.findall(r'new\("([^\"]+)", "([^\"]+)", new\[\]\{(.*?)\}, (Densities|Intensities|new\[\]\{.*?\})\)',adv)
assert len(groups)==15,len(groups)
counts={}
for key,label,items,variants in groups:
 count=len(re.findall(r'"[^\"]+"',items))*(5 if variants in ('Densities','Intensities') else len(re.findall(r'"[^\"]+"',variants)))
 counts[key]=count
assert sum(counts.values())==240,counts
loc=src/'MovieManager.Localization/Resources/Languages'
for lang in ('fa','en','de','es','fr','ar'):
 translations=json.loads((loc/(lang+'.json')).read_text(encoding='utf-8-sig'))['translations']
 for _,label,items,variants in groups:
  for key in [label]+re.findall(r'"([^\"]+)"',items)+re.findall(r'"([^\"]+)"',variants):assert key in translations,(lang,key)
 assert 'Preview advanced appearance' in translations and 'Collaboration map' in translations
assert (root/'MovieManager.sln').is_file() and (root/'installer').is_dir()
print('Themes:',len(themes),'Advanced groups:',len(groups),'presets:',sum(counts.values()),counts)
print('XML files:',len(xmls),'Languages: 6; structural checks passed.')
