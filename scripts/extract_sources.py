from pathlib import Path
import fitz, json
from docx import Document
p=Path('reference/official'); out=p/'text'; out.mkdir(exist_ok=True)
for f in p.glob('*.pdf'):
    d=fitz.open(f)
    (out/(f.stem+'.txt')).write_text('\n'.join(f'\n--- PDF PAGE {i+1} ---\n'+pg.get_text() for i,pg in enumerate(d)),encoding='utf-8')
    print(f.name,len(d),sum(len(pg.get_text()) for pg in d))
    if f.stem.startswith(('150ab','4994','0d8c')):
        r=p/'pages'/f.stem; r.mkdir(parents=True,exist_ok=True)
        pages=range(42,61) if f.stem.startswith('150ab') else range(len(d))
        for i in pages: d[i].get_pixmap(matrix=fitz.Matrix(1.4,1.4)).save(r/f'{i+1:02}.png')
doc=Document(next(p.glob('*.docx')))
tables=[[[c.text for c in row.cells] for row in t.rows] for t in doc.tables]
(out/'codes.json').write_text(json.dumps(tables,ensure_ascii=False,indent=2),encoding='utf-8')
print(json.dumps(tables,ensure_ascii=False,indent=2))
