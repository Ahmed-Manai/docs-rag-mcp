import os
d='/tmp/fx/src'; os.makedirs(d, exist_ok=True); os.chdir(d)
open('travel-policy.html','w',encoding='utf-8').write("""<!DOCTYPE html><html><head><meta charset="utf-8"><title>Travel policy</title></head><body>
<h1>Travel policy</h1>
<p>Book economy class for flights under six hours. Don’t book “business class” – it isn’t refunded.</p>
<h2>Hotels</h2>
<p>The nightly limit depends on the city.</p>
<table border="1"><tr><td>City</td><td>Nightly limit</td></tr><tr><td>Paris</td><td>€180</td></tr><tr><td>Tunis</td><td>€120</td></tr></table>
<h2>Receipts</h2>
<ul><li>Keep every receipt for ninety days.</li><li>Upload them to the expense tool within a week.</li></ul>
<h2>Approvals</h2>
<p>Your manager approves any trip that costs more than €2,000.</p>
</body></html>""")
from pptx import Presentation
from pptx.util import Inches
from pptx.enum.shapes import MSO_SHAPE
p = Presentation()
s = p.slides.add_slide(p.slide_layouts[1]); s.shapes.title.text = "Launch plan"
tf = s.placeholders[1].text_frame; tf.text = "Pilot with three customers in March"; tf.add_paragraph().text = "General availability in June"
s.notes_slide.notes_text_frame.text = "Mention that the pilot customers asked for SSO"
s2 = p.slides.add_slide(p.slide_layouts[5]); s2.shapes.title.text = "Prices"
t = s2.shapes.add_table(3, 2, Inches(1), Inches(2), Inches(6), Inches(2)).table
for r,(a,b) in enumerate([("Tier","Price per seat"),("Team","$20"),("Enterprise","Contact sales")]): t.cell(r,0).text=a; t.cell(r,1).text=b
p.save('launch-plan.pptx')
from openpyxl import Workbook
wb = Workbook(); ws = wb.active; ws.title = "Prices"
for row in [("Tier","Seats","Price per seat"),("Team",5,20),("Enterprise",None,"Contact sales")]: ws.append(row)
h = wb.create_sheet("Internal"); h.append(["Discount floor", 0.3]); h.sheet_state = "hidden"
g = wb.create_sheet("Glossary"); g.append(["SSO","Single sign-on"]); g.append(["Seat","One named user"])
wb.save('price-list.xlsx')
print('ok')
