const { src, dest } = require('gulp');
const fs = require('fs');
const path = require('path');

/**
 * Configuration for libraries to copy from node_modules to wwwroot/lib
 */
const libraries = [
  {
    name: 'adminlte4',
    src: ['node_modules/adminlte4/dist/{css,js}/*.{css,js,css.min,js.min}'],
    dest: 'wwwroot/lib/adminlte4/dist'
  },
  {
    name: 'bootstrap',
    src: 'node_modules/bootstrap/dist/**/*.{css,js,min.css,min.js}',
    dest: 'wwwroot/lib/bootstrap/dist'
  },
  {
    name: 'chart.js',
    src: 'node_modules/chart.js/dist/chart.umd.js',
    dest: 'wwwroot/lib'
  },
  {
    name: 'bootstrap-icons',
    src: 'node_modules/bootstrap-icons/font/**/*.{css,js,min.css,min.js,woff,woff2}',
    dest: 'wwwroot/lib/bootstrap-icons'
  },
  {
    name: 'jquery',
    src: 'node_modules/jquery/dist/**/*.{js,min.js}',
    dest: 'wwwroot/lib/jquery/dist'
  },
  {
    name: 'jquery-validation',
    src: 'node_modules/jquery-validation/dist/**/*.{js,min.js}',
    dest: 'wwwroot/lib/jquery-validation/dist'
  },
  {
    name: 'jquery-validation-unobtrusive',
    src: 'node_modules/jquery-validation-unobtrusive/dist/**/*.{js,min.js}',
    dest: 'wwwroot/lib/jquery-validation-unobtrusive/dist'
  }
];

/**
 * Task to copy library files from node_modules to wwwroot/lib
 */
function copyLibs(cb) {
  libraries.forEach(lib => {
    console.log(`copying ${lib.name}`)
    src(lib.src, { allowEmpty: true })
      .pipe(dest(lib.dest));
  });
  cb();
}

// Export the task
exports.copyLibs = copyLibs;
exports.default = copyLibs;
