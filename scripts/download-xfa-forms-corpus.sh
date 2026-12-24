#!/usr/bin/env bash
# XFA forms from many authors, for form scripts, layout and filling.
#
# The 58 forms of the pdf.js test list that no other corpus here has (the other six are in xfa-real and
# pdfjs), under their pdf.js names. Most are government forms; the rest are bank, insurance and
# tutorial forms and a few tiny test files. 16 are encrypted and open with an empty password.
# Each file is pinned by SHA-256, so a moved or changed one fails instead of silently changing the
# corpus. Output: test-pdfs/xfa-forms/ (gitignored); the forms belong to their publishers and are never
# committed.
set -uo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DEST="$ROOT/test-pdfs/xfa-forms"
mkdir -p "$DEST"
failed=0

fetch() { # name url sha256
  local out="$DEST/$1" got
  if [[ -f "$out" ]] && [[ "$(shasum -a 256 "$out" | cut -d" " -f1)" == "$3" ]]; then echo "ok      $1"; return; fi
  if ! curl -sfL --proto '=https' --proto-redir '=https' --retry 3 -m 180 "$2" -o "$out.part"; then
    rm -f "$out.part"; echo "DOWNLOAD FAILED for $1" >&2; failed=$((failed+1)); return
  fi
  got="$(shasum -a 256 "$out.part" | cut -d" " -f1)"
  if [[ "$got" != "$3" ]]; then
    rm -f "$out.part"; echo "CHECKSUM MISMATCH for $1: got $got, expected $3" >&2; failed=$((failed+1)); return
  fi
  mv "$out.part" "$out"; echo "fetched $1"
}

# HSBC France card dispute
fetch hsbc.pdf "https://web.archive.org/web/20210607145115/https://www.hsbc.fr/content/dam/hsbc/fr/docs/pib/Contestation-Transaction-Carte-Bancaire.pdf" 44102d5daf77b8d3ff7ca3ceabbe6d968e47e90a7e9e51fef4590032e7d4561f
# Poland IFT-3R income statement
fetch issue13748.pdf "https://github.com/mozilla/pdf.js/files/6849364/IFT-3R.7._v1-1E.pdf" f9363c379653660f4d9c098293909beab26fdd8782609252c044d9c07bfccf64
# Poland bank FATCA/CRS statement
fetch issue13751.pdf "https://github.com/mozilla/pdf.js/files/6834770/Oswiadczenie_o_statusie_FATCA_i_CRS-1.pdf" 362e0e7964fd0dd018cadb1afec1bfbf6e8a0bd3aadc984a480f775208291d6f
# Belgium Group S payroll form
fetch issue13756.pdf "https://github.com/mozilla/pdf.js/files/6842290/Attestation_d.occupation.pdf" 283edc82a6ac7f158600a6c1d0be3bc7c0e9a34e74a17cb54e8b94173a91cabf
# Ohio election and voting survey
fetch xfa_annual_voting_survey.pdf "https://web.archive.org/web/20210509141345/https://www.sos.state.oh.us/globalassets/elections/directives/2020/dir2020-25_eavsform.pdf" 04a32da0b3b26daf877962283765c9f3e4e3e2410916632374a876ac9a98f161
# Canada IRM 0002 gender identifier change
fetch xfa_bug1716047.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9226577" 380713dc7ad97b8e5baa099d9c59d213263a4d650c4aa183dd220161aef354b8
# Canada privacy complaint (PIPEDA)
fetch xfa_bug1716380.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9227435" 610d09eb3ad7dfaf179414b5576b2bb6402d820449b242b192a0aaa7c7004a58
# Spain data protection rights request
fetch xfa_bug1716809.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9227437" e7d123e2584b14d112285943bbf42d2a7d56e160e2e8ae507bb3b7eaf03fa6d6
# EU court claim form (Spanish)
fetch xfa_bug1716816.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9227455" c7e75171ce4e71e5db4f97a7f4b43a7f1f7c89b4708c82c102a3986c6669c2e0
# Italy building start notice (SCIA)
fetch xfa_bug1716980.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9227656" 94701a9a5b4b1da798a666a36b5c9de6c814318bc3d9a612f6e3551781bb899a
# Tutorial: dynamic fields
fetch xfa_bug1717668_1.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9228387" 59f5f4ec4464fb834134026c99e854d1fdf8a93915fccd7f10eb89e17fd6725b
# UK HMRC C1800 CHIEF access request
fetch xfa_bug1717668_2.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9228727" 5bbfb642a2bb4f9a0f1371388d3b07ae0885a9f8e8b5a1ed43b6e7a66767f38c
# UK HMRC R&D form
fetch xfa_bug1717668_3.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9228728" a30ae02d5627e4125fbb26869e9d8f2e4a38de0bce4e07baf80d42897debb194
# US urgent care insurance application
fetch xfa_bug1717668_4.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9229381" 7ccd2295a7f1f9de91ed0f2fbe3f72d35998bc81f25a446b83cc8a8c99724880
# Tutorial: master pages
fetch xfa_bug1717681.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9228400" 77ee4bee847d72ce59621450efb140d3ae04981af21f7ea33f7dd8404c6de9bc
# American Film Institute lists
fetch xfa_bug1717805.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9228507" 9ddabc8534c6f3bd1094ae86210e80e05c2bc31ac3790e36982ac4d2d36d9f82
# Canada IMM 5650 job offer (French)
fetch xfa_bug1718037.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9228741" bd6b9afe9160d508f586e6cb25d4b8de17c70bf7adb4f73a13ff0ac46eff3165
# UK Export Finance drawing application
fetch xfa_bug1718053.pdf "https://bug1718053.bmoattachments.org/attachment.cgi?id=9228759" deebb00b2e2c326e1d2f249dd22899ba483bac37206496391dcffc60fa978e01
# Styria (Austria) parking application
fetch xfa_bug1718521_1.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9229396" 31c9909d2e93a71ac8a1d0c1731a2e093732be39bb1e796f4091aa5dc153bebc
# US transit pass order
fetch xfa_bug1718521_2.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9229409" 3f7b7ba40a3cfa37ac78fcbcd684f37ecc9fd1b4280a3b669600104889ad4e2d
# HAW Hamburg exam office form
fetch xfa_bug1718521_3.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9229430" 933cf451772e43f9ce0cd70c2e5bf282ae4d49049e36dba5b772115bd1e896c9
# Minnesota adoption and foster care application
fetch xfa_bug1718670_1.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9229317" 6e01d1b98fc4638c0ebc8933018004128285ff9798fc170efb88bae86eb34f77
# Nedbank (South Africa) form
fetch xfa_bug1718725.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9229341" 316503648b4c55a82ac56114c45a99f580b26990fb5498f450acd2d0e43b606c
# US N-400 naturalization application
fetch xfa_bug1718735.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9229357" d8bd0c61a18cc1b4eaf7338338ba582c39a8a18f656ae9505195c52e5f605c91
# Romania EU funding application
fetch xfa_bug1718740.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9229373" 5837270b51099c9da5ac46a7fdb1ca3e9fbba8b189d69d473293017edd15a659
# Texas civil docketing statement
fetch xfa_bug1718741.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9229375" 4d6b60740bcffbff4aa1b21b5f29a78316c52c82eacb73db1e9d8ec64f2a2c31
# Poland PIT-37 tax return
fetch xfa_bug1720888.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9231559" 2ff85101affc59e2ece772c9d93c9d817aed47c24ba746ba15fcaac66e05a75d
# EU court claim form (Spanish), second copy
fetch xfa_bug1721600.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9232367" b852c502d66a9dabb56e7084f0b30cae4e80a907af61682dde0d3eb15d69e889
# Nedbank maintenance request
fetch xfa_bug1722029.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9233058" 87b83ef023cfe7a657edd4e1735e5d6bba08d34a940148c00231ec49d873a8ca
# RESA form of about 100 pages
fetch xfa_bug1722030_1.pdf "https://bug1722030.bmoattachments.org/attachment.cgi?id=9232840" b844b38aa08313d40d4e0d1cbf2931ac40162e0b1808697c1c5e52c1f37ead8c
# US FAA cancellation memo
fetch xfa_bug1722038.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9232853" 7a21423f09ad7479acc9ca34f001437085f514766683f29923b1580b6d5c2568
# Canada IMM 5650 (French), second copy
fetch xfa_bug1729877.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9240352" 8a90c9f7327a8f023ae78d45b4b1247a33a2f78e4518811005ea7b69dcb45145
# Tutorial: resetting fields
fetch xfa_bug1735738.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9227382" 7e4b5f4ee917029f102944e1a6b8039ccd5edc97b638ea1fcdfbed2f3be1876f
# EU medical device incident report
fetch xfa_bug1739502.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9249303" ff3208b97e2c076c509745d8037c70454eda935bc740587b48c857bea45fe44c
# Texas H1805 SNAP rights
fetch xfa_bug1998843.pdf "https://bugzilla.mozilla.org/attachment.cgi?id=9525217" 786db6707575a03aef9073b5aa63f9e7355907ae38c815e4d323d98a40b47cc2
# Ohio candidate petition certificate
fetch xfa_candidate_petitions.pdf "https://web.archive.org/web/20210509141453/https://www.sos.state.oh.us/globalassets/elections/directives/2020/dir2020-15_independentcandidatepetitions2020signedextended.pdf" 5a1c445a2d3e398041bd8d41a04447910b51c00dc8142d38c729e1ccdb36c612
# DHL shipment form
fetch xfa_dhl_shipment.pdf "https://web.archive.org/web/20210621073147/https://www.dhl.com/content/dam/downloads/g0/express/emailship_page/globalpage/dhl_emailship_pdfclient_my_en.pdf" 65ca40347228a77f542ccbc75efe0cc4ce439d899af7b1a9913d4fd73a063229
# Canada fish import licence
fetch xfa_fish_licence.pdf "https://web.archive.org/web/20210609130056/https://inspection.canada.ca/DAM/DAM-food-aliments/STAGING/text-texte/c5704_re_1357758804123_eng.pdf" d89216e804a56129e149b4b71f7047a897228455474a2ccc6949eda4c9baae7b
# Canada IMM 1344 sponsorship
fetch xfa_imm1344e.pdf "https://web.archive.org/web/20201111224144/https://www.canada.ca/content/dam/ircc/migration/ircc/english/pdf/kits/forms/imm1344e.pdf" aa502cb2ed7cf57d7084f543215626148cc37d70c70034c7086dfee420aae559
# France Cerfa 12156-05
fetch xfa_issue13213.pdf "https://github.com/mozilla/pdf.js/files/6290046/cerfa_12156-05.pdf" 42cfb79a76a606645ba44fd23c2609d0859f397f5347ce95dec60bcfd26a6270
# Client questionnaire
fetch xfa_issue13500.pdf "https://github.com/mozilla/pdf.js/files/6602628/Acrobat.pdf" f3afee915311790ddbfecb5d5d1c30d4ff055ac7e06f5cf0c5572850bdc03859
# India LLP Form 1
fetch xfa_issue13556.pdf "https://web.archive.org/web/20210422084343/https://mail.gnome.org/archives/evince-list/2013-November/pdfNC0hkVW67a.pdf" 6ec04bf930307a32f995f7d2ba840d334efe623306065afc275b7ec233e0bd9e
# Ohio PR-06 preschool evaluation
fetch xfa_issue13584.pdf "https://web.archive.org/web/20210518165046/http://education.ohio.gov/getattachment/Topics/Special-Education/Preschool-Special-Education/ETR-Preschool-Planning-Form.pdf.aspx" 8ffe7dfe47733a314179c0d6d3dfda5826739f6db02290c174a96e25971098fc
# US IRS Form 941 (2012)
fetch xfa_issue13597.pdf "https://web.archive.org/web/20210710141547/https://help.adobe.com/en_US/livecycle/11.0/SampleForms/941/Form.pdf" dc5a5cf9d3679c5493603fbfc48875ca4c2572650ab55b452ce96d3072802dce
# Ontario standard lease
fetch xfa_issue13611.pdf "https://github.com/mozilla/pdf.js/files/6695365/2229E.pdf" 16ce00360b01b94270bf04022c365c53ec622f5d83c56390c29338ab219f091f
# Lucas County (Ohio) appointment form
fetch xfa_issue13631.pdf "https://web.archive.org/web/20210627155758/https://www.co.lucas.oh.us/DocumentCenter/View/44843/WIBApplicationForm" 59e0169e08d82a877d880e16e71113cfd1836174b926eabe04e0712eb02f33f7
# Germany Kug 101 short-time work notice
fetch xfa_issue13633.pdf "https://web.archive.org/web/20210703155102/https://www.jobcenter-remscheid.de/files/jobcenter-remscheid/download/anzeige-kug101_ba013134.pdf" 8622b4a925f02ab5c6a25e7a714e3b4fd81b85d89e0e8d3399c1456bb91b2137
# Luxembourg VAT form
fetch xfa_issue13634.pdf "https://web.archive.org/web/20210510183636/https://guichet.public.lu/dam-assets/catalogue-formulaires/tva/tva-option-aic-pers-morales/tva-option-aic-pers-morale-DE.pdf" 3902904a85746256ed8db091588798ec0137c689f6cf5f38a84d82f672da054e
# Canada classification instructions (French)
fetch xfa_issue13668.pdf "https://web.archive.org/web/20210711170923/https://www.placementsmondiauxsunlife.com/content/dam/sunlife/regional/canada/documents/slgi/4839-I-F.pdf" cab02632d3f508131eecfe028493a2745623d670e601e043cdec897c3315bf04
# India MGT-7 annual return
fetch xfa_issue13679.pdf "https://github.com/mozilla/pdf.js/files/6768253/Form_MGT-7.pdf" 37f1749d83f114a29b551a7fb41555f590c6d5befe982d21f134c12c3585fea6
# Canada IMM 5710 (French)
fetch xfa_issue13855.pdf "https://github.com/mozilla/pdf.js/files/6924738/imm5710f.1.pdf" e1a5a1b49c076d535de6a8d75a30070d0cc5595e75f09a38a0c1829f1477b9a1
# India MGT-14
fetch xfa_issue13994.pdf "https://github.com/mozilla/pdf.js/files/7138335/Form_MGT-14-try-1.pdf" f0ed91159b12c2f118d3e372a61390d28635f44b5d4fb382778e51fc4cb9e29a
# Canada IMM 5669 Schedule A
fetch xfa_issue14071.pdf "https://github.com/mozilla/pdf.js/files/7225677/eimm5669e.2.pdf" f1bbb76bbeb34cb1c1177ec0d6340121f20e916b40de22dec4dc068a52fd823a
# Belgium data breach notice
fetch xfa_issue14144.pdf "https://github.com/mozilla/pdf.js/files/7352426/FormDB2_fr.pdf" edd089ae2928df985abc020d1066b63e775500f7939742b16fe316892593679b
# Georgia DOL-4N tax and wage report
fetch xfa_issue14150.pdf "https://github.com/mozilla/pdf.js/files/7528643/dol4n.pdf" e15b55d741145618299a511ff7f4e51ab99d4014ff52822ae474486026488942
# Tiny test file
fetch xfa_issue14315.pdf "https://raw.githubusercontent.com/mozilla/pdf.js/master/test/pdfs/xfa_issue14315.pdf" d039a40ea28384bae8d1a24929a4288aae1aeb433c441fd39c04fad618fa6f19
# Tiny test file: rich text
fetch xfa_issue22023.pdf "https://raw.githubusercontent.com/mozilla/pdf.js/master/test/pdfs/xfa_issue22023.pdf" d05c01e28f093cf0c1aa9bde79474709ae9339ff4b8c7760ec5fc19ce52bf3ba
# Tiny test file: no fonts
fetch xfa_without_dr_fonts.pdf "https://raw.githubusercontent.com/mozilla/pdf.js/master/test/pdfs/xfa_without_dr_fonts.pdf" bf4675f9b579e5b4b1c70d56c3083c2b467e01a947d7a872d3eb4ee3624160ca

if [[ "$failed" -gt 0 ]]; then echo "$failed form(s) not fetched" >&2; exit 1; fi
