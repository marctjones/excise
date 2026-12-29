import java.io.File;
import java.nio.file.Path;
import java.util.List;
import org.apache.pdfbox.cos.COSName;
import org.apache.pdfbox.pdmodel.PDDocument;
import org.apache.pdfbox.pdmodel.PDPage;
import org.apache.pdfbox.pdmodel.PDResources;
import org.apache.pdfbox.pdmodel.common.PDRectangle;
import org.apache.pdfbox.pdmodel.fdf.FDFDocument;
import org.apache.pdfbox.pdmodel.font.PDType1Font;
import org.apache.pdfbox.pdmodel.font.Standard14Fonts;
import org.apache.pdfbox.pdmodel.interactive.form.PDAcroForm;
import org.apache.pdfbox.pdmodel.interactive.form.PDTextField;
import org.ofdrw.font.Font;
import org.ofdrw.layout.OFDDoc;
import org.ofdrw.layout.PageLayout;
import org.ofdrw.layout.VirtualPage;
import org.ofdrw.layout.element.Img;
import org.ofdrw.layout.element.Paragraph;
import org.ofdrw.layout.element.Position;

/** Writes the OFD files with ofdrw, and a form with its data as FDF and XFDF with PDFBox. */
public class Make {
    public static void main(String[] args) throws Exception {
        Path out = Path.of(args[0]);
        ofd(out.resolve("ofd/text.ofd"), Path.of(args[1]), Path.of(args[2]));
        forms(out.resolve("forms").toFile());
    }

    private static void ofd(Path target, Path fontFile, Path picture) throws Exception {
        Font font = new Font("Sample Sans", "Sample Sans", fontFile);
        try (OFDDoc doc = new OFDDoc(target)) {
            VirtualPage first = new VirtualPage(PageLayout.A4());
            first.add(at(text("Excise sample document", font), 25, 25));
            // 20 to 60 % across, 40 to 70 % down.
            Img img = new Img(84, 89.1, picture);
            img.setPosition(Position.Absolute).setX(42d).setY(118.8);
            first.add(img);
            VirtualPage second = new VirtualPage(PageLayout.A4());
            second.add(at(text("The second page", font), 25, 25));
            doc.addVPage(first).addVPage(second);
        }
    }

    private static Paragraph text(String text, Font font) {
        return new Paragraph(text, 8d, font);
    }

    private static Paragraph at(Paragraph p, double x, double y) {
        p.setWidth(150d);
        p.setPosition(Position.Absolute).setX(x).setY(y);
        return p;
    }

    private static void forms(File folder) throws Exception {
        try (PDDocument document = new PDDocument()) {
            PDPage page = new PDPage(PDRectangle.LETTER);
            document.addPage(page);
            PDAcroForm form = new PDAcroForm(document);
            document.getDocumentCatalog().setAcroForm(form);
            PDResources resources = new PDResources();
            resources.put(COSName.HELV, new PDType1Font(Standard14Fonts.FontName.HELVETICA));
            form.setDefaultResources(resources);
            form.setDefaultAppearance("/Helv 12 Tf 0 g");
            PDTextField field = new PDTextField(form);
            field.setPartialName("name");
            var widget = field.getWidgets().get(0);
            widget.setRectangle(new PDRectangle(72, 650, 300, 24));
            widget.setPage(page);
            widget.setPrinted(true);
            page.getAnnotations().add(widget);
            form.setFields(List.of(field));
            document.save(new File(folder, "form.pdf"));

            field.setValue("Ada Sample");
            try (FDFDocument data = form.exportFDF()) {
                data.getCatalog().getFDF().setFile(new org.apache.pdfbox.pdmodel.common.filespecification.PDSimpleFileSpecification(
                    new org.apache.pdfbox.cos.COSString("form.pdf")));
                data.save(new File(folder, "data.fdf"));
                data.saveXFDF(new File(folder, "data.xfdf"));
            }
        }
    }
}
