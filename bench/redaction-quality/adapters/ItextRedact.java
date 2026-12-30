// iText pdfSweep on the tasks of the redaction comparison. AGPL: run as a program of its own, never part of Excise.
//
//   java --class-path "<jars>/*" ItextRedact.java <jobs.tsv>
//
// Each line of the file is one job: source, target, then "word" and the terms, or "area" and page,l,b,r,t for each area.
// For each job it prints the target, a tab, and "ok" or the error. Words are found with pdfSweep's own regex search.
import com.itextpdf.kernel.colors.ColorConstants;
import com.itextpdf.kernel.geom.Rectangle;
import com.itextpdf.kernel.pdf.PdfDocument;
import com.itextpdf.kernel.pdf.PdfReader;
import com.itextpdf.kernel.pdf.PdfWriter;
import com.itextpdf.pdfcleanup.PdfCleanUpLocation;
import com.itextpdf.pdfcleanup.PdfCleaner;
import com.itextpdf.pdfcleanup.autosweep.CompositeCleanupStrategy;
import com.itextpdf.pdfcleanup.autosweep.RegexBasedCleanupStrategy;

import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.List;
import java.util.regex.Pattern;

public class ItextRedact {
    public static void main(String[] args) throws Exception {
        for (String line : Files.readAllLines(Path.of(args[0]))) {
            String[] job = line.split("\t");
            String result = "ok";
            try (PdfDocument pdf = new PdfDocument(new PdfReader(job[0]), new PdfWriter(job[1]))) {
                if (job[2].equals("word")) sweepWords(pdf, job);
                else sweepAreas(pdf, job);
            } catch (Exception | Error e) {
                result = e.toString().replace('\n', ' ');
            }
            if (!result.equals("ok")) Files.deleteIfExists(Path.of(job[1]));
            System.out.println(job[1] + "\t" + result);
        }
    }

    private static void sweepWords(PdfDocument pdf, String[] job) throws Exception {
        CompositeCleanupStrategy strategy = new CompositeCleanupStrategy();
        for (int i = 3; i < job.length; i++) {
            // A space in the term also stands for the end of a line.
            Pattern term = Pattern.compile("\\Q" + job[i].replace(" ", "\\E\\s+\\Q") + "\\E", Pattern.CASE_INSENSITIVE | Pattern.UNICODE_CASE);
            strategy.add(new RegexBasedCleanupStrategy(term).setRedactionColor(ColorConstants.BLACK));
        }
        PdfCleaner.autoSweepCleanUp(pdf, strategy);
    }

    private static void sweepAreas(PdfDocument pdf, String[] job) throws Exception {
        List<PdfCleanUpLocation> areas = new ArrayList<>();
        for (int i = 3; i < job.length; i++) {
            String[] v = job[i].split(",");
            float l = Float.parseFloat(v[1]), b = Float.parseFloat(v[2]), r = Float.parseFloat(v[3]), t = Float.parseFloat(v[4]);
            areas.add(new PdfCleanUpLocation(Integer.parseInt(v[0]), new Rectangle(l, b, r - l, t - b), ColorConstants.BLACK));
        }
        PdfCleaner.cleanUp(pdf, areas);
    }
}
